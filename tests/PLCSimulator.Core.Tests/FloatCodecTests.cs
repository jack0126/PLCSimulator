using PLCSimulator.Core.Data;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class FloatCodecTests
{
    // 1.0f = 0x3F800000，字节 [3F,80,00,00]
    [Theory]
    [InlineData(FloatWordOrder.ABCD, 0x3F80, 0x0000)]
    [InlineData(FloatWordOrder.CDAB, 0x0000, 0x3F80)]
    [InlineData(FloatWordOrder.BADC, 0x803F, 0x0000)]
    [InlineData(FloatWordOrder.DCBA, 0x0000, 0x803F)]
    public void Encode_OnePointF0_AllWordOrders(FloatWordOrder order, ushort w0, ushort w1)
    {
        Assert.Equal((w0, w1), FloatCodec.Encode(1.0f, order));
    }

    [Theory]
    [InlineData(FloatWordOrder.ABCD, 0x3F80, 0x0000)]
    [InlineData(FloatWordOrder.CDAB, 0x0000, 0x3F80)]
    [InlineData(FloatWordOrder.BADC, 0x803F, 0x0000)]
    [InlineData(FloatWordOrder.DCBA, 0x0000, 0x803F)]
    public void Decode_OnePointF0_AllWordOrders(FloatWordOrder order, ushort w0, ushort w1)
    {
        Assert.Equal(1.0f, FloatCodec.Decode(w0, w1, order));
    }

    [Theory]
    [InlineData(FloatWordOrder.ABCD)]
    [InlineData(FloatWordOrder.CDAB)]
    [InlineData(FloatWordOrder.BADC)]
    [InlineData(FloatWordOrder.DCBA)]
    public void Roundtrip_VariousValues(FloatWordOrder order)
    {
        float[] values = [0f, 1.5f, -273.25f, 3.4028235E38f, float.Epsilon, float.MinValue];

        foreach (float value in values)
        {
            (ushort w0, ushort w1) = FloatCodec.Encode(value, order);
            Assert.Equal(value, FloatCodec.Decode(w0, w1, order));
        }
    }
}
