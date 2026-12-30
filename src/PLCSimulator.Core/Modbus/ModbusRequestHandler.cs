using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Modbus;

/// <summary>
/// Modbus PDU 请求处理（协议层核心，无 IO 依赖，可单元测试）：
/// 功能码 01/02/03/04 读、05/06 单写、0F/10 多写，读写统一落在 <see cref="PlcDataStore"/>。
/// 各传输/封装服务（<see cref="TcpServer"/>、<see cref="RtuServer"/>）解析出 PDU 后调用本类，
/// 异常码映射：不支持功能码→01；地址越界→02；数量超限/写入值非法→03；内部故障→04。
/// </summary>
public static class ModbusRequestHandler
{
    /// <summary>处理一条请求 PDU 并返回响应 PDU（含异常响应），任何非法输入均以异常码响应而非抛出。</summary>
    public static byte[] Process(PlcDataStore store, byte[] pdu)
    {
        byte fc = pdu[0];
        try
        {
            return fc switch
            {
                0x01 => ReadBits(store, pdu, store.CoilCount, DataArea.Coil),
                0x02 => ReadBits(store, pdu, store.DiscreteInputCount, DataArea.DiscreteInput),
                0x03 => ReadRegisters(store, pdu, store.ReadHoldingRegisters, store.HoldingRegisterCount),
                0x04 => ReadRegisters(store, pdu, store.ReadInputRegisters, store.InputRegisterCount),
                0x05 => WriteSingleCoil(store, pdu),
                0x06 => WriteSingleRegister(store, pdu),
                0x0F => WriteMultipleCoils(store, pdu),
                0x10 => WriteMultipleRegisters(store, pdu),
                _ => throw ModbusException.IllegalFunction(),
            };
        }
        catch (ModbusException ex)
        {
            return [(byte)(fc | 0x80), ex.Code];
        }
        catch (Exception)
        {
            // 防御：任何未预期故障回"从站故障"，不让单个请求拖垮服务循环
            return [(byte)(fc | 0x80), ModbusException.SlaveFailureCode];
        }
    }

    /// <summary>功能码 01/02：读线圈/离散输入。</summary>
    private static byte[] ReadBits(PlcDataStore store, byte[] pdu, int areaSize, DataArea area)
    {
        if (pdu.Length < 5)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        int qty = Frames.GetU16(pdu, 3);
        if (qty < 1 || qty > Frames.MaxBits)
        {
            throw ModbusException.IllegalDataValue();
        }
        if (addr + qty > areaSize)
        {
            throw ModbusException.IllegalDataAddress();
        }

        bool[] bits = area == DataArea.Coil
            ? store.ReadCoils(addr, qty)
            : store.ReadDiscreteInputs(addr, qty);

        int byteCount = (qty + 7) / 8;
        var response = new byte[2 + byteCount];
        response[0] = pdu[0];
        response[1] = (byte)byteCount;
        for (int i = 0; i < qty; i++)
        {
            if (bits[i])
            {
                response[2 + i / 8] |= (byte)(1 << (i % 8));
            }
        }
        return response;
    }

    /// <summary>功能码 03/04：读保持/输入寄存器。</summary>
    private static byte[] ReadRegisters(PlcDataStore store, byte[] pdu, Func<int, int, ushort[]> reader, int areaSize)
    {
        if (pdu.Length < 5)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        int qty = Frames.GetU16(pdu, 3);
        if (qty < 1 || qty > Frames.MaxReadRegisters)
        {
            throw ModbusException.IllegalDataValue();
        }
        if (addr + qty > areaSize)
        {
            throw ModbusException.IllegalDataAddress();
        }

        ushort[] values = reader(addr, qty);

        var response = new byte[2 + qty * 2];
        response[0] = pdu[0];
        response[1] = (byte)(qty * 2);
        for (int i = 0; i < qty; i++)
        {
            Frames.PutU16(response, 2 + i * 2, values[i]);
        }
        return response;
    }

    /// <summary>功能码 05：写单个线圈。</summary>
    private static byte[] WriteSingleCoil(PlcDataStore store, byte[] pdu)
    {
        if (pdu.Length < 5)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        ushort value = Frames.GetU16(pdu, 3);
        if (value != 0x0000 && value != 0xFF00)
        {
            throw ModbusException.IllegalDataValue();
        }
        if (addr >= store.CoilCount)
        {
            throw ModbusException.IllegalDataAddress();
        }

        store.WriteCoil(addr, value == 0xFF00);
        return pdu[..5];
    }

    /// <summary>功能码 06：写单个保持寄存器。</summary>
    private static byte[] WriteSingleRegister(PlcDataStore store, byte[] pdu)
    {
        if (pdu.Length < 5)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        if (addr >= store.HoldingRegisterCount)
        {
            throw ModbusException.IllegalDataAddress();
        }

        store.WriteRegister(addr, Frames.GetU16(pdu, 3));
        return pdu[..5];
    }

    /// <summary>功能码 0F：写多个线圈。</summary>
    private static byte[] WriteMultipleCoils(PlcDataStore store, byte[] pdu)
    {
        if (pdu.Length < 6)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        int qty = Frames.GetU16(pdu, 3);
        int byteCount = pdu[5];
        if (qty < 1 || qty > Frames.MaxBits || byteCount != (qty + 7) / 8 || pdu.Length != 6 + byteCount)
        {
            throw ModbusException.IllegalDataValue();
        }
        if (addr + qty > store.CoilCount)
        {
            throw ModbusException.IllegalDataAddress();
        }

        var values = new bool[qty];
        for (int i = 0; i < qty; i++)
        {
            values[i] = (pdu[6 + i / 8] >> (i % 8) & 1) != 0;
        }
        store.WriteCoils(addr, values);
        return [pdu[0], pdu[1], pdu[2], pdu[3], pdu[4]];
    }

    /// <summary>功能码 10：写多个保持寄存器。</summary>
    private static byte[] WriteMultipleRegisters(PlcDataStore store, byte[] pdu)
    {
        if (pdu.Length < 6)
        {
            throw ModbusException.IllegalDataValue();
        }

        int addr = Frames.GetU16(pdu, 1);
        int qty = Frames.GetU16(pdu, 3);
        int byteCount = pdu[5];
        if (qty < 1 || qty > Frames.MaxWriteRegisters || byteCount != qty * 2 || pdu.Length != 6 + byteCount)
        {
            throw ModbusException.IllegalDataValue();
        }
        if (addr + qty > store.HoldingRegisterCount)
        {
            throw ModbusException.IllegalDataAddress();
        }

        var values = new ushort[qty];
        for (int i = 0; i < qty; i++)
        {
            values[i] = Frames.GetU16(pdu, 6 + i * 2);
        }
        store.WriteRegisters(addr, values);
        return [pdu[0], pdu[1], pdu[2], pdu[3], pdu[4]];
    }
}
