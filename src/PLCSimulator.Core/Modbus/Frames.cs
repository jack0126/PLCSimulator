using System.Runtime.CompilerServices;

namespace PLCSimulator.Core.Modbus;

/// <summary>Modbus 异常响应：携带异常码（01 非法功能 / 02 非法地址 / 03 非法数据值 / 04 从站故障）。</summary>
public sealed class ModbusException : Exception
{
    /// <summary>异常码：不支持的功能码。</summary>
    public const byte IllegalFunctionCode = 1;
    /// <summary>异常码：数据地址越界。</summary>
    public const byte IllegalDataAddressCode = 2;
    /// <summary>异常码：数量/长度/写入值非法。</summary>
    public const byte IllegalDataValueCode = 3;
    /// <summary>异常码：从站内部故障。</summary>
    public const byte SlaveFailureCode = 4;

    /// <summary>异常码（写入响应 PDU 第 2 字节）。</summary>
    public byte Code { get; }

    /// <summary>按异常码构造，消息文本为「Modbus 异常码 XX」（十六进制）。</summary>
    public ModbusException(byte code) : base($"Modbus 异常码 {code:X2}") => Code = code;

    /// <summary>不支持的功能码（01）。</summary>
    public static ModbusException IllegalFunction() => new(IllegalFunctionCode);
    /// <summary>数据地址越界（02）。</summary>
    public static ModbusException IllegalDataAddress() => new(IllegalDataAddressCode);
    /// <summary>数量/长度/写入值非法（03）。</summary>
    public static ModbusException IllegalDataValue() => new(IllegalDataValueCode);
}

/// <summary>MBAP 头：事务 ID 2B + 协议 ID 2B + 长度 2B + 单元 ID 1B。</summary>
public readonly record struct MbapHeader(ushort TransactionId, ushort ProtocolId, ushort Length, byte UnitId);

/// <summary>MBAP / PDU 编解码。</summary>
public static class Frames
{
    /// <summary>MBAP 头固定长度。</summary>
    public const int MbapLength = 7;

    /// <summary>PDU 总长上限（含功能码 1 字节）。</summary>
    public const int MaxPduLength = 253;

    /// <summary>读寄存器单次上限。</summary>
    public const int MaxReadRegisters = 125;

    /// <summary>写多寄存器单次上限（Write Multiple Registers 规范上限）。</summary>
    public const int MaxWriteRegisters = 123;

    /// <summary>线圈/离散输入单次读写上限。</summary>
    public const int MaxBits = 1968;

    /// <summary>解析 MBAP 头。缓冲区不足 7 字节时返回 false。</summary>
    public static bool TryParseMbap(ReadOnlySpan<byte> buffer, out MbapHeader header)
    {
        if (buffer.Length < MbapLength)
        {
            header = default;
            return false;
        }

        header = new MbapHeader(
            TransactionId: (ushort)(buffer[0] << 8 | buffer[1]),
            ProtocolId: (ushort)(buffer[2] << 8 | buffer[3]),
            Length: (ushort)(buffer[4] << 8 | buffer[5]),
            UnitId: buffer[6]);
        return true;
    }

    /// <summary>组装完整 TCP 帧：MBAP 头 + PDU。</summary>
    public static byte[] BuildFrame(ushort transactionId, byte unitId, ReadOnlySpan<byte> pdu)
    {
        var frame = new byte[MbapLength + pdu.Length];
        frame[0] = (byte)(transactionId >> 8);
        frame[1] = (byte)transactionId;
        frame[2] = 0; // 协议 ID 固定 0
        frame[3] = 0;
        ushort length = (ushort)(pdu.Length + 1); // 长度字段 = 单元 ID + PDU
        frame[4] = (byte)(length >> 8);
        frame[5] = (byte)length;
        frame[6] = unitId;
        pdu.CopyTo(frame.AsSpan(MbapLength));
        return frame;
    }

    /// <summary>从 offset 处读取大端 16 位值。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort GetU16(ReadOnlySpan<byte> data, int offset)
        => (ushort)(data[offset] << 8 | data[offset + 1]);

    /// <summary>在 offset 处写入大端 16 位值。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void PutU16(Span<byte> data, int offset, ushort value)
    {
        data[offset] = (byte)(value >> 8);
        data[offset + 1] = (byte)value;
    }
}
