using System.Text;
using PLCSimulator.Core.Modbus;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class Crc16Tests
{
    [Fact]
    public void Compute_KnownVector_123456789()
    {
        // CRC-16/MODBUS 校验向量："123456789" → 0x4B37
        ushort crc = Crc16.Compute(Encoding.ASCII.GetBytes("123456789"));

        Assert.Equal(0x4B37, crc);
    }

    [Fact]
    public void Append_KnownRequestFrame()
    {
        // 经典示例：01 03 00 00 00 0A → CRC = C5 CD（低字节在前）
        byte[] frame = Crc16.Append([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A]);

        Assert.Equal([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD], frame);
    }

    [Fact]
    public void Validate_Roundtrip()
    {
        byte[] frame = Crc16.Append([0x01, 0x06, 0x00, 0x64, 0x12, 0x34]);

        Assert.True(Crc16.Validate(frame));
    }

    [Fact]
    public void Validate_CorruptedFrame_ReturnsFalse()
    {
        byte[] frame = Crc16.Append([0x01, 0x06, 0x00, 0x64, 0x12, 0x34]);
        frame[2] ^= 0xFF;

        Assert.False(Crc16.Validate(frame));
    }

    [Fact]
    public void Validate_TooShort_ReturnsFalse()
    {
        Assert.False(Crc16.Validate([0x01]));
    }
}
