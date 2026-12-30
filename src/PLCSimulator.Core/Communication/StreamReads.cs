using System.Net.Sockets;

namespace PLCSimulator.Core.Communication;

/// <summary>网络流读取辅助：各协议通道按报文头长度定长取流的公共原语。</summary>
internal static class StreamReads
{
    /// <summary>从流中精确读满 count 字节；对端提前关闭时抛 <see cref="EndOfStreamException"/>。</summary>
    public static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, count - read), ct);
            if (n == 0)
            {
                throw new EndOfStreamException();
            }
            read += n;
        }
        return buffer;
    }
}
