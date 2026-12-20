namespace PLCSimulator.Core.Modbus;

/// <summary>Modbus RTU CRC16（查表法，多项式 0xA001）。</summary>
public static class Crc16
{
    private static readonly ushort[] Table = BuildTable();

    private static ushort[] BuildTable()
    {
        var table = new ushort[256];
        for (int i = 0; i < 256; i++)
        {
            ushort crc = (ushort)i;
            for (int j = 0; j < 8; j++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
            table[i] = crc;
        }
        return table;
    }

    /// <summary>计算数据的 CRC16 值（初值 0xFFFF，查表法）。</summary>
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in data)
        {
            crc = (ushort)((crc >> 8) ^ Table[(crc ^ b) & 0xFF]);
        }
        return crc;
    }

    /// <summary>校验帧尾 CRC（低字节在前）。</summary>
    public static bool Validate(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2)
        {
            return false;
        }
        return Compute(frame[..^2]) == (ushort)(frame[^2] | frame[^1] << 8);
    }

    /// <summary>计算 CRC 并以小端追加到数据尾部。</summary>
    public static byte[] Append(ReadOnlySpan<byte> data)
    {
        ushort crc = Compute(data);
        var frame = new byte[data.Length + 2];
        data.CopyTo(frame);
        frame[^2] = (byte)crc;
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }
}
