using PLCSimulator.Core.Data;
using PLCSimulator.Core.Modbus;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class RequestHandlerTests
{
    private readonly PlcDataStore _store = new();

    private static byte[] U16(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            bytes[i * 2] = (byte)(values[i] >> 8);
            bytes[i * 2 + 1] = (byte)values[i];
        }
        return bytes;
    }

    // ---------- 功能码 01 读线圈 ----------

    [Fact]
    public void Fc01_ReadCoils_PackedLsbFirst()
    {
        _store.WriteCoils(0, [true, false, true, true, false, false, false, true]);

        byte[] response = ModbusRequestHandler.Process(_store, [0x01, .. U16(0, 8)]);

        Assert.Equal([0x01, 0x01, 0b1000_1101], response);
    }

    [Fact]
    public void Fc01_ReadCoils_QuantityOverLimit_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x01, .. U16(0, Frames.MaxBits + 1)]);

        Assert.Equal([0x81, 0x03], response);
    }

    [Fact]
    public void Fc01_ReadCoils_QuantityZero_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x01, .. U16(0, 0)]);

        Assert.Equal([0x81, 0x03], response);
    }

    [Fact]
    public void Fc01_ReadCoils_AddressBeyondArea_Exception02()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x01, .. U16(65530, 8)]);

        Assert.Equal([0x81, 0x02], response);
    }

    // ---------- 功能码 02 读离散输入 ----------

    [Fact]
    public void Fc02_ReadDiscreteInputs_AllZero()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x02, .. U16(0, 16)]);

        Assert.Equal([0x02, 0x02, 0x00, 0x00], response);
    }

    // ---------- 功能码 03 读保持寄存器 ----------

    [Fact]
    public void Fc03_ReadHoldingRegisters()
    {
        _store.WriteRegisters(100, [0x1234, 0x5678]);

        byte[] response = ModbusRequestHandler.Process(_store, [0x03, .. U16(100, 2)]);

        Assert.Equal([0x03, 0x04, 0x12, 0x34, 0x56, 0x78], response);
    }

    [Fact]
    public void Fc03_ReadHoldingRegisters_QuantityOver125_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x03, .. U16(0, Frames.MaxReadRegisters + 1)]);

        Assert.Equal([0x83, 0x03], response);
    }

    [Fact]
    public void Fc03_ReadHoldingRegisters_MaxQuantity125_Succeeds()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x03, .. U16(0, Frames.MaxReadRegisters)]);

        Assert.Equal(0x03, response[0]);
        Assert.Equal(250, response[1]);
        Assert.Equal(252, response.Length);
    }

    // ---------- 功能码 04 读输入寄存器 ----------

    [Fact]
    public void Fc04_ReadInputRegisters()
    {
        // 输入寄存器区对主站只读，初始全 0（由规则引擎/手动编辑驱动）
        byte[] response = ModbusRequestHandler.Process(_store, [0x04, .. U16(0, 1)]);

        Assert.Equal([0x04, 0x02, 0x00, 0x00], response);
    }

    // ---------- 功能码 05 写单个线圈 ----------

    [Fact]
    public void Fc05_WriteSingleCoilOn_EchoesRequest()
    {
        byte[] request = [0x05, .. U16(5, 0xFF00)];

        byte[] response = ModbusRequestHandler.Process(_store, request);

        Assert.Equal(request, response);
        Assert.True(_store.ReadCoils(5, 1)[0]);
    }

    [Fact]
    public void Fc05_WriteSingleCoilOff()
    {
        _store.WriteCoil(5, true);

        byte[] response = ModbusRequestHandler.Process(_store, [0x05, .. U16(5, 0x0000)]);

        Assert.Equal([0x05, .. U16(5, 0)], response);
        Assert.False(_store.ReadCoils(5, 1)[0]);
    }

    [Fact]
    public void Fc05_WriteSingleCoil_IllegalValue_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x05, .. U16(5, 0x1234)]);

        Assert.Equal([0x85, 0x03], response);
    }

    // ---------- 功能码 06 写单个保持寄存器 ----------

    [Fact]
    public void Fc06_WriteSingleRegister_EchoesRequest()
    {
        byte[] request = [0x06, .. U16(200, 0xABCD)];

        byte[] response = ModbusRequestHandler.Process(_store, request);

        Assert.Equal(request, response);
        Assert.Equal(0xABCD, _store.ReadHoldingRegisters(200, 1)[0]);
    }

    // ---------- 功能码 0F 写多个线圈 ----------

    [Fact]
    public void Fc0F_WriteMultipleCoils_EchoesAddrQty()
    {
        byte[] request = [0x0F, .. U16(10, 5), 0x01, 0b0000_1011];

        byte[] response = ModbusRequestHandler.Process(_store, request);

        Assert.Equal([0x0F, .. U16(10, 5)], response);
        bool[] bits = _store.ReadCoils(10, 5);
        Assert.True(bits[0]);
        Assert.True(bits[1]);
        Assert.False(bits[2]);
        Assert.True(bits[3]);
        Assert.False(bits[4]);
    }

    [Fact]
    public void Fc0F_WriteMultipleCoils_ByteCountMismatch_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x0F, .. U16(10, 10), 0x01, 0xFF, 0x00]);

        Assert.Equal([0x8F, 0x03], response);
    }

    [Fact]
    public void Fc0F_WriteMultipleCoils_QuantityOverLimit_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x0F, .. U16(0, Frames.MaxBits + 1), 0xFF]);

        Assert.Equal([0x8F, 0x03], response);
    }

    // ---------- 功能码 10 写多个寄存器 ----------

    [Fact]
    public void Fc10_WriteMultipleRegisters_EchoesAddrQty()
    {
        byte[] request = [0x10, .. U16(300, 3), 0x06, .. U16(1, 2, 3)];

        byte[] response = ModbusRequestHandler.Process(_store, request);

        Assert.Equal([0x10, .. U16(300, 3)], response);
        Assert.Equal([1, 2, 3], _store.ReadHoldingRegisters(300, 3));
    }

    [Fact]
    public void Fc10_WriteMultipleRegisters_QuantityOver123_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x10, .. U16(0, Frames.MaxWriteRegisters + 1), 0xF6]);

        Assert.Equal([0x90, 0x03], response);
    }

    [Fact]
    public void Fc10_WriteMultipleRegisters_MaxQuantity123_Succeeds()
    {
        ushort[] values = Enumerable.Range(0, Frames.MaxWriteRegisters).Select(i => (ushort)i).ToArray();
        byte[] request = [0x10, .. U16(0, Frames.MaxWriteRegisters), (byte)(Frames.MaxWriteRegisters * 2), .. U16(values)];

        byte[] response = ModbusRequestHandler.Process(_store, request);

        Assert.Equal([0x10, .. U16(0, Frames.MaxWriteRegisters)], response);
        Assert.Equal(values, _store.ReadHoldingRegisters(0, Frames.MaxWriteRegisters));
    }

    // ---------- 异常与防御 ----------

    [Fact]
    public void UnknownFunctionCode_Exception01()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x0B, .. U16(0, 1)]);

        Assert.Equal([0x8B, 0x01], response);
    }

    [Fact]
    public void TruncatedRequest_Exception03()
    {
        byte[] response = ModbusRequestHandler.Process(_store, [0x03, 0x00, 0x00]);

        Assert.Equal([0x83, 0x03], response);
    }

    [Fact]
    public void SmallArea_AddressBeyondCustomSize_Exception02()
    {
        var smallStore = new PlcDataStore(coilCount: 16);

        byte[] response = ModbusRequestHandler.Process(smallStore, [0x01, .. U16(8, 16)]);

        Assert.Equal([0x81, 0x02], response);
    }
}
