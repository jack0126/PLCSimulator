using System.Buffers.Binary;

namespace PLCSimulator.Core.Data;

/// <summary>Float32 字序（用字节序 [B0,B1,B2,B3] 定义，B0 为最高有效字节）。</summary>
public enum FloatWordOrder
{
    /// <summary>标准 IEEE 大端 [A,B,C,D]。</summary>
    ABCD,
    /// <summary>字交换 [C,D,A,B]，Modicon 常用默认。</summary>
    CDAB,
    /// <summary>字内字节交换 [B,A,D,C]。</summary>
    BADC,
    /// <summary>全反转（小端）[D,C,B,A]。</summary>
    DCBA,
}

/// <summary>Float32 与寄存器对的字序编解码。</summary>
public static class FloatCodec
{
    /// <summary>按字序把寄存器对解码为 float。</summary>
    public static float Decode(ushort word0, ushort word1, FloatWordOrder order)
    {
        byte[] bytes = ToBytes(word0, word1, order);
        return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes));
    }

    /// <summary>按字序把 float 编码为寄存器对。</summary>
    public static (ushort Word0, ushort Word1) Encode(float value, FloatWordOrder order)
    {
        int bits = BitConverter.SingleToInt32Bits(value);
        byte a = (byte)(bits >> 24);
        byte b = (byte)(bits >> 16);
        byte c = (byte)(bits >> 8);
        byte d = (byte)bits;
        return order switch
        {
            FloatWordOrder.ABCD => (Join(a, b), Join(c, d)),
            FloatWordOrder.CDAB => (Join(c, d), Join(a, b)),
            FloatWordOrder.BADC => (Join(b, a), Join(d, c)),
            FloatWordOrder.DCBA => (Join(d, c), Join(b, a)),
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };
    }

    private static byte[] ToBytes(ushort word0, ushort word1, FloatWordOrder order)
    {
        byte a = (byte)(word0 >> 8);
        byte b = (byte)word0;
        byte c = (byte)(word1 >> 8);
        byte d = (byte)word1;
        return order switch
        {
            FloatWordOrder.ABCD => [a, b, c, d],
            FloatWordOrder.CDAB => [c, d, a, b],
            FloatWordOrder.BADC => [b, a, d, c],
            FloatWordOrder.DCBA => [d, c, b, a],
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };
    }

    private static ushort Join(byte high, byte low) => (ushort)(high << 8 | low);
}
