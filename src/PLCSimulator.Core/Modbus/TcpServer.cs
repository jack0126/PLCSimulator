using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.Core.Modbus;

/// <summary>TCP 服务参数。</summary>
public sealed class TcpServerOptions
{
    /// <summary>监听地址，默认 127.0.0.1，避免端口意外暴露。</summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>监听端口，502 若被占用可改用 1502。</summary>
    public int Port { get; init; } = 502;

    /// <summary>最大客户端数。</summary>
    public int MaxClients { get; init; } = 8;

    /// <summary>空闲超时（秒）：超过该时长未收到新请求的客户端将被踢除；≤0 表示不踢除。</summary>
    public int IdleTimeoutSeconds { get; init; } = 60;

    /// <summary>UnitId 过滤：null 接受任意 UnitId；指定值则只响应该 UnitId 的请求。</summary>
    public byte? UnitIdFilter { get; init; } = null;
}

/// <summary>
/// Modbus TCP 通道（<see cref="ICommChannel"/> 实现）：TcpListener + async/await，
/// 每客户端一个读循环，支持多客户端并发；PDU 处理委托 <see cref="ModbusRequestHandler"/>。
/// </summary>
public sealed class TcpServer : ICommChannel, IAsyncDisposable
{
    private readonly PlcDataStore _store;
    private readonly TcpServerOptions _options;
    private readonly TrafficLog _log;
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private CancellationTokenSource? _cts;
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <summary>注入数据区、服务参数（省略用默认回环 502）与通讯日志（省略时自建独立日志）。</summary>
    public TcpServer(PlcDataStore store, TcpServerOptions? options = null, TrafficLog? log = null)
    {
        _store = store;
        _options = options ?? new TcpServerOptions();
        _log = log ?? new TrafficLog();
    }

    /// <summary>是否正在监听并接受客户端。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>当前连接的客户端数。</summary>
    public int ClientCount => _clients.Count;

    /// <summary>实际监听端口（支持 Port=0 由系统分配）。</summary>
    public int Port { get; private set; }

    /// <summary>通讯日志（环形缓冲）。</summary>
    public TrafficLog Log => _log;

    /// <summary>开始监听并启动接受循环；已在运行时抛 <see cref="InvalidOperationException"/>。ct 供外部联动停止。</summary>
    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("TcpServer 已在运行");
        }

        _listener = new TcpListener(_options.Address, _options.Port);
        _listener.Start(_options.MaxClients);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IsRunning = true;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>停止监听、断开全部客户端并等待接受循环退出；未运行时为空操作。</summary>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        _cts!.Cancel();
        _listener!.Stop();
        foreach (var client in _clients.Keys)
        {
            client.Close();
        }
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
        }
        _cts.Dispose();
        _cts = null;
    }

    /// <summary>释放资源（等价于 <see cref="StopAsync"/>）。</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                if (IsRunning)
                {
                    continue;
                }
                return;
            }
            catch (ObjectDisposedException)
            {
                // listener 已被 StopAsync 关闭，accept 循环退出
                return;
            }

            if (_clients.Count >= _options.MaxClients)
            {
                client.Close();
                continue;
            }
            _clients[client] = 0;
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            var stream = client.GetStream();
            // 空闲踢除：每轮读取前重置超时，超时触发即断开该客户端
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var idleTimeout = _options.IdleTimeoutSeconds > 0
                ? TimeSpan.FromSeconds(_options.IdleTimeoutSeconds)
                : System.Threading.Timeout.InfiniteTimeSpan;
            while (!ct.IsCancellationRequested && client.Connected)
            {
                // 读 MBAP 头
                idleCts.CancelAfter(idleTimeout);
                byte[] header = await ReadExactAsync(stream, Frames.MbapLength, idleCts.Token);
                if (!Frames.TryParseMbap(header, out MbapHeader mbap) || mbap.ProtocolId != 0)
                {
                    break; // 非法 MBAP 头（协议标识必须为 0），断开
                }

                int pduLength = mbap.Length - 1;
                if (pduLength < 1 || pduLength > Frames.MaxPduLength)
                {
                    break; // 长度字段非法，断开
                }

                byte[] pdu = await ReadExactAsync(stream, pduLength, idleCts.Token);
                byte[] request = new byte[header.Length + pdu.Length];
                header.CopyTo(request, 0);
                pdu.CopyTo(request, header.Length);
                _log.Add(TrafficDirection.Rx, request);

                // UnitId 过滤：不匹配则静默不响应
                if (_options.UnitIdFilter is byte filter && mbap.UnitId != filter)
                {
                    continue;
                }

                byte[] responsePdu = ModbusRequestHandler.Process(_store, pdu);
                byte[] frame = Frames.BuildFrame(mbap.TransactionId, mbap.UnitId, responsePdu);
                _log.Add(TrafficDirection.Tx, frame);
                await stream.WriteAsync(frame, ct);
            }
        }
        catch (Exception)
        {
            // 客户端断开、取消等 —— 统一走 finally 清理
        }
        finally
        {
            _clients.TryRemove(client, out _);
            client.Close();
        }
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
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
