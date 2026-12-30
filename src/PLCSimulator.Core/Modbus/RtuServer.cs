using System.Diagnostics;
using System.IO.Ports;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.Core.Modbus;

/// <summary>RTU 服务参数。</summary>
public sealed class RtuServerOptions
{
    /// <summary>串口名（如 COM3）。</summary>
    public string PortName { get; init; } = "COM3";
    /// <summary>波特率。</summary>
    public int BaudRate { get; init; } = 9600;
    /// <summary>数据位。</summary>
    public int DataBits { get; init; } = 8;
    /// <summary>校验位。</summary>
    public Parity Parity { get; init; } = Parity.None;
    /// <summary>停止位。</summary>
    public StopBits StopBits { get; init; } = StopBits.One;

    /// <summary>UnitId 过滤：null 接受任意；广播帧（UnitId 0）始终只执行不回帧。</summary>
    public byte? UnitIdFilter { get; init; } = null;
}

/// <summary>
/// 按帧间静默切帧的缓冲器（RTU 正确性核心）。
/// 上位机侧帧内字节间隔可能被 OS 调度打散，必须按静默切帧而非按预期长度切帧。
/// </summary>
public sealed class RtuFrameAssembler
{
    private readonly List<byte> _buffer = new();
    private readonly double _gapMs;
    private double _lastMs;

    /// <summary>静默切帧阈值（ms），一般取 <see cref="RtuServer.FrameGapMs"/> 的 3.5 字符时间。</summary>
    public RtuFrameAssembler(double gapMs)
    {
        _gapMs = gapMs;
    }

    /// <summary>喂入一个字节及其毫秒时间戳；静默超时或长度+CRC 双校验命中时返回完整帧。</summary>
    public byte[]? Feed(byte b, double timestampMs)
    {
        if (_buffer.Count > 0 && timestampMs - _lastMs >= _gapMs)
        {
            var flushed = _buffer.ToArray();
            _buffer.Clear();
            _buffer.Add(b);
            _lastMs = timestampMs;
            return flushed;
        }
        _buffer.Add(b);
        _lastMs = timestampMs;

        // 批量交付会抹平帧间时间差：按主站请求预期长度 + CRC 校验提前成帧，
        // 避免同批到达的两帧被合成一帧双双丢弃；长度不可判定或 CRC 不符时回退静默切帧。
        if (TryExpectedLength(_buffer, out int length) && _buffer.Count >= length)
        {
            var frame = new byte[length];
            _buffer.CopyTo(0, frame, 0, length);
            if (Crc16.Validate(frame))
            {
                _buffer.RemoveRange(0, length);
                return frame;
            }
        }
        return null;
    }

    /// <summary>主站请求帧的预期总长（含单元号与 CRC）；无法判定时返回 false。</summary>
    private static bool TryExpectedLength(List<byte> buffer, out int length)
    {
        length = 0;
        if (buffer.Count < 2)
        {
            return false;
        }
        switch (buffer[1])
        {
            case 0x0F or 0x10: // 多写：字节数位于第 7 字节
                if (buffer.Count < 7)
                {
                    return false;
                }
                length = 9 + buffer[6];
                return true;
            case 0x07: // 读异常状态：unitId+fc+crc
                length = 4;
                return true;
            case 0x0B: // 读通讯事件计数：unitId+fc+count+crc
                length = 6;
                return true;
            case 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x08:
                length = 8;
                return true;
            default:
                // 0x0C 等变长/罕见功能码长度不可判定，回退静默切帧
                return false;
        }
    }

    /// <summary>无新字节到达时调用：静默已超时则冲刷缓冲帧。</summary>
    public byte[]? FlushIfIdle(double timestampMs)
    {
        if (_buffer.Count == 0 || timestampMs - _lastMs < _gapMs)
        {
            return null;
        }
        var frame = _buffer.ToArray();
        _buffer.Clear();
        return frame;
    }
}

/// <summary>
/// Modbus RTU 通道（<see cref="ICommChannel"/> 实现）：SerialPort 收发，帧间静默 ≥3.5 字符时间判定帧边界；
/// PDU 处理委托 <see cref="ModbusRequestHandler"/>。串口操作为同步实现，异步签名仅为对齐通道契约。
/// </summary>
public sealed class RtuServer : ICommChannel
{
    /// <summary>串口单次读超时（ms）：读循环按此粒度轮询，兼顾响应取消与 CPU 占用。</summary>
    private const int PortReadTimeoutMs = 20;
    /// <summary>读循环空闲轮询间隔（ms）。</summary>
    private const int PollIntervalMs = 1;
    /// <summary>端口异常（如被拔出）后的重试间隔（ms）。</summary>
    private const int PortErrorRetryDelayMs = 50;
    /// <summary>Stop 时等待读循环退出的上限（ms）。</summary>
    private const int StopJoinWaitMs = 1000;
    /// <summary>单次串口读取缓冲上限（字节）。</summary>
    private const int ReadBufferSize = 512;

    private readonly PlcDataStore _store;
    private readonly RtuServerOptions _options;
    private readonly TrafficLog _log;
    private readonly object _stateLock = new();
    private SerialPort? _port;
    private CancellationTokenSource? _cts;
    private Task? _readLoop;
    private int _crcErrorCount;

    /// <summary>注入数据区、串口参数与通讯日志（省略时自建独立日志）。</summary>
    public RtuServer(PlcDataStore store, RtuServerOptions options, TrafficLog? log = null)
    {
        _store = store;
        _options = options;
        _log = log ?? new TrafficLog();
    }

    /// <summary>是否运行中（串口已打开且读循环在跑）。</summary>
    public bool IsRunning { get; private set; }
    /// <summary>串口名（配置只读视图）。</summary>
    public string PortName => _options.PortName;
    /// <summary>波特率（配置只读视图）。</summary>
    public int BaudRate => _options.BaudRate;
    /// <summary>启动以来 CRC 校验失败帧累计数。</summary>
    public int CrcErrorCount => _crcErrorCount;
    /// <summary>报文通讯日志（环形缓冲）。</summary>
    public TrafficLog Log => _log;

    /// <summary>3.5 字符时间（ms）；波特率 > 19200 时按规范固定 1.75ms。</summary>
    public static double FrameGapMs(int baudRate)
    {
        if (baudRate > 19200)
        {
            return 1.75;
        }
        return 3.5 * 11.0 * 1000 / baudRate;
    }

    /// <summary>打开串口并启动后台读循环；已在运行时抛 <see cref="InvalidOperationException"/>。ct 供外部联动停止（当前实现随 Stop 关闭，未使用）。</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        lock (_stateLock)
        {
            ChannelLifecycle.ThrowIfRunning(IsRunning, "RtuServer");
            var port = new SerialPort(
                _options.PortName, _options.BaudRate, _options.Parity, _options.DataBits, _options.StopBits);
            port.ReadTimeout = PortReadTimeoutMs;
            port.Open();
            _port = port;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            _readLoop = Task.Run(() => ReadLoop(port, _cts.Token));
        }
        return Task.CompletedTask;
    }

    /// <summary>停止读循环并关闭串口（等待上限 1 秒）；未运行时为空操作。</summary>
    public Task StopAsync()
    {
        lock (_stateLock)
        {
            if (!IsRunning)
            {
                return Task.CompletedTask;
            }
            IsRunning = false;
            _cts!.Cancel();
            try
            {
                _readLoop!.Wait(StopJoinWaitMs);
            }
            catch (AggregateException)
            {
                // 读循环因端口关闭退出，属正常
            }
            _port!.Close();
            _port.Dispose();
            _port = null;
        }
        return Task.CompletedTask;
    }

    private void ReadLoop(SerialPort port, CancellationToken ct)
    {
        var assembler = new RtuFrameAssembler(FrameGapMs(_options.BaudRate));
        var watch = Stopwatch.StartNew();
        var buffer = new byte[ReadBufferSize];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                int available = port.BytesToRead;
                if (available > 0)
                {
                    int n = port.Read(buffer, 0, Math.Min(available, buffer.Length));
                    double now = watch.Elapsed.TotalMilliseconds;
                    for (int i = 0; i < n; i++)
                    {
                        byte[]? frame = assembler.Feed(buffer[i], now + i * 0.05);
                        if (frame != null)
                        {
                            HandleFrame(frame);
                        }
                    }
                }
                byte[]? idleFrame = assembler.FlushIfIdle(watch.Elapsed.TotalMilliseconds);
                if (idleFrame != null)
                {
                    HandleFrame(idleFrame);
                }
                Thread.Sleep(PollIntervalMs);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                if (!ct.IsCancellationRequested)
                {
                    Thread.Sleep(PortErrorRetryDelayMs); // 端口异常（如被拔出），稍后重试
                }
            }
        }
    }

    private void HandleFrame(byte[] frame)
    {
        if (!Crc16.Validate(frame))
        {
            Interlocked.Increment(ref _crcErrorCount);
            return;
        }
        _log.Add(TrafficDirection.Rx, frame);
        byte[]? response = ProcessFrame(_store, frame, _options.UnitIdFilter);
        if (response != null && IsRunning)
        {
            _log.Add(TrafficDirection.Tx, response);
            _port?.Write(response, 0, response.Length);
        }
    }

    /// <summary>
    /// 处理一条完整 RTU 帧（无串口依赖，可单元测试）：CRC 校验 → UnitId 过滤 → 广播不回帧 → 复用 <see cref="ModbusRequestHandler"/> 的 PDU 处理。
    /// </summary>
    public static byte[]? ProcessFrame(PlcDataStore store, byte[] frame, byte? unitIdFilter = null)
    {
        if (frame.Length < 4 || !Crc16.Validate(frame))
        {
            return null;
        }
        byte unitId = frame[0];
        byte[] pdu = frame[1..^2];
        if (unitId != 0 && unitIdFilter is byte filter && unitId != filter)
        {
            return null;
        }
        byte[] responsePdu = ModbusRequestHandler.Process(store, pdu);
        if (unitId == 0)
        {
            return null; // 广播只执行不回帧
        }
        return Crc16.Append([unitId, .. responsePdu]);
    }
}
