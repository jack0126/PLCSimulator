namespace PLCSimulator.Core.Logging;

/// <summary>报文方向（相对本机通讯服务）。</summary>
public enum TrafficDirection
{
    /// <summary>收到上位机请求。</summary>
    Rx,
    /// <summary>发送给上位机的响应。</summary>
    Tx,
}

/// <summary>
/// 一条报文日志：时间戳 / 方向 / 字节数 / 空格分隔的十六进制文本；
/// <paramref name="Text"/> 为可选的可读标注（如 MQTT 的 topic 说明），UI 优先展示它。
/// </summary>
public sealed record TrafficLogEntry(DateTime Timestamp, TrafficDirection Direction, int Size, string Hex, string? Text = null);

/// <summary>
/// 报文级通讯日志：环形缓冲（默认 1000 条），高频通信时 UI 不洪泛。
/// </summary>
public sealed class TrafficLog
{
    private readonly object _lock = new();
    private readonly TrafficLogEntry[] _buffer;
    private int _head;
    private int _count;

    /// <summary>累计收包数（覆盖旧条目不减少，<see cref="Clear"/> 清零）。</summary>
    public int RxCount { get; private set; }
    /// <summary>累计发包数（同 <see cref="RxCount"/>）。</summary>
    public int TxCount { get; private set; }

    /// <summary>按容量创建（默认 1000 条）。</summary>
    public TrafficLog(int capacity = 1000)
    {
        _buffer = new TrafficLogEntry[capacity];
    }

    /// <summary>追加一条报文（线程安全）：写入环形缓冲并按方向累计计数，满容量覆盖最旧条目；text 为可选可读标注。</summary>
    public void Add(TrafficDirection direction, byte[] data, string? text = null)
    {
        var entry = new TrafficLogEntry(DateTime.Now, direction, data.Length, FormatHex(data), text);
        lock (_lock)
        {
            _buffer[_head] = entry;
            _head = (_head + 1) % _buffer.Length;
            if (_count < _buffer.Length)
            {
                _count++;
            }
            if (direction == TrafficDirection.Rx)
            {
                RxCount++;
            }
            else
            {
                TxCount++;
            }
        }
    }

    /// <summary>按时间顺序（旧 → 新）取当前缓冲快照。</summary>
    public TrafficLogEntry[] Snapshot()
    {
        lock (_lock)
        {
            var result = new TrafficLogEntry[_count];
            int start = (_head - _count + _buffer.Length) % _buffer.Length;
            for (int i = 0; i < _count; i++)
            {
                result[i] = _buffer[(start + i) % _buffer.Length];
            }
            return result;
        }
    }

    /// <summary>清空缓冲并将收发计数归零。</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_buffer);
            _head = 0;
            _count = 0;
            RxCount = 0;
            TxCount = 0;
        }
    }

    private static string FormatHex(byte[] data)
    {
        string hex = Convert.ToHexString(data);
        var parts = new string[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            parts[i] = hex.Substring(i * 2, 2);
        }
        return string.Join(' ', parts);
    }
}
