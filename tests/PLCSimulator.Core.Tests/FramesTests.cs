using PLCSimulator.Core.Modbus;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class FramesTests
{
    [Fact]
    public void TryParseMbap_ValidFrame_ParsesAllFields()
    {
        byte[] frame = [0x12, 0x34, 0x00, 0x00, 0x00, 0x07, 0x05];

        Assert.True(Frames.TryParseMbap(frame, out MbapHeader header));
        Assert.Equal(0x1234, header.TransactionId);
        Assert.Equal(0, header.ProtocolId);
        Assert.Equal(7, header.Length);
        Assert.Equal(5, header.UnitId);
    }

    [Fact]
    public void TryParseMbap_TooShort_ReturnsFalse()
    {
        byte[] frame = [0x12, 0x34, 0x00, 0x00];

        Assert.False(Frames.TryParseMbap(frame, out _));
    }

    [Fact]
    public void BuildFrame_CorrectMbapLayout()
    {
        byte[] pdu = [0x03, 0x00, 0x00, 0x00, 0x0A];

        byte[] frame = Frames.BuildFrame(0x0001, 0x01, pdu);

        Assert.Equal(12, frame.Length);
        Assert.Equal([0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01], frame[..7]);
        Assert.Equal(pdu, frame[7..]);
    }

    [Fact]
    public void BuildFrame_ParseRoundtrip()
    {
        byte[] pdu = [0x10, 0x00, 0x64, 0x00, 0x02, 0x04, 0x11, 0x11, 0x22, 0x22];

        byte[] frame = Frames.BuildFrame(0xBEEF, 0xFF, pdu);

        Assert.True(Frames.TryParseMbap(frame, out MbapHeader header));
        Assert.Equal(0xBEEF, header.TransactionId);
        Assert.Equal(0xFF, header.UnitId);
        Assert.Equal(pdu.Length + 1, header.Length);
        Assert.Equal(pdu, frame[Frames.MbapLength..]);
    }

    [Fact]
    public void U16_BigEndianRoundtrip()
    {
        Span<byte> buffer = stackalloc byte[2];

        Frames.PutU16(buffer, 0, 0xABCD);

        Assert.Equal(0xAB, buffer[0]);
        Assert.Equal(0xCD, buffer[1]);
        Assert.Equal(0xABCD, Frames.GetU16(buffer, 0));
    }
}
