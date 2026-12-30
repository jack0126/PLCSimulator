using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.Core.Enip;

/// <summary>
/// EtherNet/IP 通道（<see cref="ICommChannel"/> 实现）：监听 44818/TCP 提供 CIP 显式消息
/// （RegisterSession / SendRRData / SendUnitData，符号寻址读写面板四区），监听 44818/UDP
/// 应答 ListIdentity 广播发现；仅显式消息，不支持 ForwardOpen 隐式 I/O。
/// 报文编解码与请求处理见 <see cref="EnipProtocol"/> 与 <see cref="EnipRequestHandler"/>；
/// 端口占用等启动失败抛异常（App 层转提示文本）。
/// </summary>
public sealed class EnipChannel : ICommChannel
{
    private readonly PlcDataStore _store;
    private readonly EnipChannelOptions _options;
    private readonly TrafficLog _log;
    private readonly EnipIdentityInfo _identity;
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private TcpListener? _listener;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Task? _udpLoop;
    private uint _nextSession;
    private int _errorCount;
    private IPAddress _advertisedAddress = IPAddress.Loopback;

    /// <summary>注入数据区、通道参数与通讯日志（省略时自建独立日志）。</summary>
    public EnipChannel(PlcDataStore store, EnipChannelOptions options, TrafficLog? log = null)
    {
        _store = store;
        _options = options;
        _log = log ?? new TrafficLog();
        _identity = new EnipIdentityInfo(
            options.VendorId, DeviceType: 14, ProductCode: 1,
            MajorRevision: 1, MinorRevision: 0, Status: 0,
            SerialNumber: 0x504C4353, // "PLCS"
            ProductName: options.ProductName, State: 0xFF);
    }

    /// <summary>通道已启动（监听中）。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>实际监听端口（支持 Port=0 由系统分配）。</summary>
    public int Port { get; private set; }

    /// <summary>当前 TCP 客户端连接数。</summary>
    public int ClientCount => _clients.Count;

    /// <summary>启动以来 CIP 错误应答（非法路径/类型/只读写入等）累计次数。</summary>
    public int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>通讯日志（环形缓冲）。</summary>
    public TrafficLog Log => _log;

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("EnipChannel 已在运行");
        }

        IPAddress host = _options.ListenLocalOnly ? IPAddress.Loopback : IPAddress.Any;
        _advertisedAddress = host.Equals(IPAddress.Any) ? ResolveLanAddress() : IPAddress.Loopback;
        _listener = new TcpListener(host, _options.Port);
        _listener.Start(Math.Max(1, _options.MaxClients));
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        try
        {
            _udp = new UdpClient(new IPEndPoint(host, Port));
            _udp.EnableBroadcast = true;
        }
        catch
        {
            // UDP 绑定失败回滚已启动的 TCP 监听，否则端口被泄漏的 listener 占用、通道无法重启
            _udp?.Close();
            _udp = null;
            _listener.Stop();
            _listener = null;
            throw;
        }
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IsRunning = true;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _udpLoop = Task.Run(() => UdpLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        _cts!.Cancel();
        _listener!.Stop();
        _udp!.Close();
        foreach (var client in _clients.Keys)
        {
            client.Close();
        }
        await WhenDone(_acceptLoop);
        await WhenDone(_udpLoop);
        _cts.Dispose();
        _cts = null;
        _acceptLoop = null;
        _udpLoop = null;
    }

    private static async Task WhenDone(Task? loop)
    {
        if (loop is null)
        {
            return;
        }
        try
        {
            await loop;
        }
        catch (Exception)
        {
            // 停止竞态（取消/套接字关闭）统一忽略
        }
    }

    /// <summary>0.0.0.0 监听时 ListIdentity 应答里广播的网卡 IPv4；取不到回退 127.0.0.1。</summary>
    private static IPAddress ResolveLanAddress()
    {
        try
        {
            foreach (IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                {
                    return a;
                }
            }
        }
        catch (SocketException)
        {
            // 主机名解析失败回退
        }
        return IPAddress.Loopback;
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
            catch (Exception)
            {
                return; // 取消或 listener 已停止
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

    /// <summary>每客户端一条读循环：会话句柄与连接绑定，非法帧头直接断开。</summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        uint session = 0;
        try
        {
            NetworkStream stream = client.GetStream();
            // 空闲踢除（对齐 Modbus TcpServer）：每轮读取前重置超时，超时触发即断开该客户端
            using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var idleTimeout = _options.IdleTimeoutSeconds > 0
                ? TimeSpan.FromSeconds(_options.IdleTimeoutSeconds)
                : System.Threading.Timeout.InfiniteTimeSpan;
            while (!ct.IsCancellationRequested && client.Connected)
            {
                idleCts.CancelAfter(idleTimeout);
                byte[] headerBuf = await ReadExactAsync(stream, EnipProtocol.HeaderLength, idleCts.Token);
                if (!EnipProtocol.TryParseHeader(headerBuf, out EnipHeader header))
                {
                    break;
                }
                byte[] payload = header.Length > 0
                    ? await ReadExactAsync(stream, header.Length, idleCts.Token)
                    : [];

                switch (header.Command)
                {
                    case EnipProtocol.CmdRegisterSession:
                    {
                        session = Interlocked.Increment(ref _nextSession);
                        byte[] reply = EnipProtocol.BuildPacket(
                            EnipProtocol.CmdRegisterSession, session, EnipProtocol.StatusSuccess,
                            header.Context, EnipProtocol.BuildRegisterSessionReplyPayload());
                        await stream.WriteAsync(reply, ct);
                        _log.Add(TrafficDirection.Rx, [.. headerBuf, .. payload], "EIP RX RegisterSession");
                        _log.Add(TrafficDirection.Tx, reply, $"EIP TX RegisterSession OK handle=0x{session:X8}");
                        break;
                    }
                    case EnipProtocol.CmdUnregisterSession:
                    {
                        // 规范无应答；复位会话，连接保留可再次 RegisterSession
                        session = 0;
                        _log.Add(TrafficDirection.Rx, [.. headerBuf, .. payload], "EIP RX UnregisterSession");
                        break;
                    }
                    case EnipProtocol.CmdSendRRData:
                    case EnipProtocol.CmdSendUnitData:
                    {
                        if (session == 0 || header.SessionHandle != session)
                        {
                            byte[] errReply = EnipProtocol.BuildPacket(
                                header.Command, header.SessionHandle, EnipProtocol.StatusInvalidSession, header.Context, []);
                            await stream.WriteAsync(errReply, ct);
                            _log.Add(TrafficDirection.Rx, [.. headerBuf, .. payload], "EIP RX 显式消息（会话无效）");
                            _log.Add(TrafficDirection.Tx, errReply, "EIP TX 会话无效 0x650");
                            Interlocked.Increment(ref _errorCount);
                            continue;
                        }
                        byte[]? cip = ExtractCip(payload);
                        if (cip is null)
                        {
                            return; // CPF 结构非法，断开该客户端
                        }
                        byte[] cipReply = EnipRequestHandler.Process(_store, _options.Areas, _identity, cip);
                        if (cipReply.Length > 2 && cipReply[2] != EnipProtocol.CipSuccess)
                        {
                            Interlocked.Increment(ref _errorCount);
                        }
                        byte[] replyPayload = EnipProtocol.BuildSendDataPayload(cipReply);
                        byte[] reply = EnipProtocol.BuildPacket(
                            header.Command, session, EnipProtocol.StatusSuccess, header.Context, replyPayload);
                        await stream.WriteAsync(reply, ct);
                        _log.Add(TrafficDirection.Rx, [.. headerBuf, .. payload], $"EIP RX {DescribeCip(cip, inbound: true)}");
                        _log.Add(TrafficDirection.Tx, reply, $"EIP TX {DescribeCip(cipReply, inbound: false)}");
                        break;
                    }
                    default:
                    {
                        byte[] errReply = EnipProtocol.BuildPacket(
                            header.Command, header.SessionHandle, EnipProtocol.StatusInvalidCommand, header.Context, []);
                        await stream.WriteAsync(errReply, ct);
                        _log.Add(TrafficDirection.Rx, [.. headerBuf, .. payload], $"EIP RX 命令 0x{header.Command:X4}");
                        _log.Add(TrafficDirection.Tx, errReply, $"EIP TX 命令不支持 0x{header.Command:X4}");
                        break;
                    }
                }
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

    /// <summary>UDP 读循环：仅应答 ListIdentity（0x0063），其余报文忽略。</summary>
    private async Task UdpLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _udp!.ReceiveAsync(ct);
            }
            catch (Exception)
            {
                return; // 取消或套接字已关闭
            }
            if (!EnipProtocol.TryParseHeader(result.Buffer, out EnipHeader header) || header.Command != EnipProtocol.CmdListIdentity)
            {
                continue;
            }
            byte[] reply = EnipProtocol.BuildListIdentityResponse(_identity, _advertisedAddress, Port, header.Context);
            _log.Add(TrafficDirection.Rx, result.Buffer, "EIP RX ListIdentity (UDP)");
            try
            {
                await _udp.SendAsync(reply, result.RemoteEndPoint, ct);
                _log.Add(TrafficDirection.Tx, reply, $"EIP TX ListIdentity {_identity.ProductName} :{Port}");
            }
            catch (Exception)
            {
                // 应答失败（对端已退出等）忽略
            }
        }
    }

    /// <summary>从 SendRRData/SendUnitData 载荷提取 CIP 报文副本（async 方法内不能持有 span 局部变量）。</summary>
    private static byte[]? ExtractCip(byte[] payload)
    {
        return EnipProtocol.TryExtractCipMessage(payload, out var span) ? span.ToArray() : null;
    }

    /// <summary>把 CIP 报文概括为可读文本（日志标注）：请求如 "Read HR0"，应答附状态。</summary>
    private string DescribeCip(ReadOnlySpan<byte> cip, bool inbound)
    {
        if (cip.Length < 2)
        {
            return "CIP 报文过短";
        }
        byte service = inbound ? cip[0] : (byte)(cip[0] & 0x7F);
        string svc = service switch
        {
            EnipProtocol.SvcRead => "Read",
            EnipProtocol.SvcWrite => "Write",
            EnipProtocol.SvcGetAttributeSingle => "GetAttributeSingle",
            _ => $"0x{service:X2}",
        };
        string target = "";
        if (EnipProtocol.TryParseCipRequest(cip, out _, out var path, out _, out _)
            && EnipProtocol.TryDecodePath(_options.Areas, path, out EnipTarget t, out _))
        {
            target = t.Kind == EnipTargetKind.Symbol ? $" {SymbolName(t.Area, t.Index)}" : " Identity";
        }
        if (inbound)
        {
            return $"{svc}{target}";
        }
        byte status = cip.Length > 2 ? cip[2] : (byte)0xFF;
        return $"{svc}{target} {(status == 0 ? "OK" : $"err 0x{status:X2}")}";
    }

    /// <summary>日志用符号名：区名取启动快照端口名（未自定义即 X/Y/IR/HR）。</summary>
    private string SymbolName(EnipSymbolArea area, int index) => area switch
    {
        EnipSymbolArea.Input => $"{_options.Areas.InputName}{index}",
        EnipSymbolArea.Output => $"{_options.Areas.OutputName}{index}",
        EnipSymbolArea.Ir => $"{_options.Areas.IrName}{index}",
        _ => $"{_options.Areas.HrName}{index}",
    };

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
