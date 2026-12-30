using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PLCSimulator.Core.Enip;

namespace EtherNetIPDemo;

/// <summary>
/// 最小 EtherNet/IP 显式消息客户端（仅 TCP 会话 + UDP ListIdentity 发现，不做 ForwardOpen 隐式 I/O）：
/// 报文编解码复用 PLCSimulator.Core 的 EnipProtocol，与集成测试同款裸 socket 手写请求。
/// </summary>
internal sealed class EnipClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;

    private EnipClient(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
    }

    /// <summary>RegisterSession 成功后的会话句柄。</summary>
    public uint SessionHandle { get; private set; }

    /// <summary>连接并完成 RegisterSession 握手。</summary>
    public static async Task<EnipClient> ConnectAsync(IPAddress host, int port)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port);
        }
        catch (SocketException ex)
        {
            tcp.Dispose();
            throw new Exception($"无法连接 {host}:{port}：请确认模拟器已启动且配置页勾选了 EtherNet/IP 通道（{ex.Message}）", ex);
        }
        EnipClient client = new(tcp);
        await client.SendPacketAsync(EnipProtocol.BuildPacket(
            EnipProtocol.CmdRegisterSession, 0, 0, 0, [0x01, 0x00, 0x00, 0x00]));
        (EnipHeader reply, _) = await client.ReceivePacketAsync();
        if (reply.Status != EnipProtocol.StatusSuccess || reply.SessionHandle == 0)
        {
            throw new Exception($"RegisterSession 失败：封装状态 0x{reply.Status:X}");
        }
        client.SessionHandle = reply.SessionHandle;
        return client;
    }

    /// <summary>组装符号读请求（不带元素数，标量读，四区通用），供会话注销后的原始发送使用。</summary>
    public static byte[] BuildReadRequest(string symbol) => BuildCipRequest(EnipProtocol.SvcRead, symbol);

    /// <summary>经 SendRRData 发送一条 CIP 报文，返回（封装状态, CIP 应答报文）；封装状态非 0 时应答为空。</summary>
    public async Task<(uint EncapStatus, byte[] Cip)> SendCipAsync(byte[] cipRequest)
    {
        await SendPacketAsync(EnipProtocol.BuildPacket(
            EnipProtocol.CmdSendRRData, SessionHandle, 0, 0, EnipProtocol.BuildSendDataPayload(cipRequest)));
        (EnipHeader header, byte[] payload) = await ReceivePacketAsync();
        if (header.Status != EnipProtocol.StatusSuccess)
        {
            return (header.Status, []);
        }
        byte[]? cip = ExtractCip(payload);
        return (header.Status, cip ?? throw new Exception("应答缺少 CIP 数据 item"));
    }

    /// <summary>读符号，返回（CIP 通用状态, 值：位区 bool / 寄存器区 ushort）。</summary>
    public async Task<(byte Status, object? Value)> ReadAsync(string symbol)
    {
        (_, byte[] cip) = await SendCipAsync(BuildReadRequest(symbol));
        byte status = CipStatus(cip);
        if (status != EnipProtocol.CipSuccess || cip.Length < 7)
        {
            return (status, null);
        }
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(cip.AsSpan(4));
        return type switch
        {
            EnipProtocol.CipTypeBool => (status, cip[6] != 0),
            EnipProtocol.CipTypeUint when cip.Length >= 8 => (status, BinaryPrimitives.ReadUInt16LittleEndian(cip.AsSpan(6))),
            _ => throw new Exception($"未知 CIP 数据类型头 0x{type:X4}"),
        };
    }

    /// <summary>写位区符号（裸 BOOL 值），返回 CIP 通用状态。</summary>
    public async Task<byte> WriteBitAsync(string symbol, bool value)
    {
        (_, byte[] cip) = await SendCipAsync(BuildCipRequest(EnipProtocol.SvcWrite, symbol, (byte)(value ? 1 : 0)));
        return CipStatus(cip);
    }

    /// <summary>写寄存器区符号（裸 UINT 小端值），返回 CIP 通用状态。</summary>
    public async Task<byte> WriteWordAsync(string symbol, ushort value)
    {
        (_, byte[] cip) = await SendCipAsync(BuildCipRequest(
            EnipProtocol.SvcWrite, symbol, (byte)(value & 0xFF), (byte)(value >> 8)));
        return CipStatus(cip);
    }

    /// <summary>读 Identity 对象单个属性（类 1 实例 1，属性 1~8），返回（CIP 通用状态, 原始数据段）。</summary>
    public async Task<(byte Status, byte[] Data)> GetIdentityAttributeAsync(byte attribute)
    {
        byte[] path = [0x20, 0x01, 0x24, 0x01, 0x30, attribute];
        var req = new byte[2 + path.Length];
        req[0] = EnipProtocol.SvcGetAttributeSingle;
        req[1] = (byte)(path.Length / 2);
        path.CopyTo(req, 2);
        (_, byte[] cip) = await SendCipAsync(req);
        return (CipStatus(cip), cip.Length > 4 ? cip[4..] : []);
    }

    /// <summary>注销会话（按规范服务端不应答）。</summary>
    public async Task UnregisterAsync() => await SendPacketAsync(
        EnipProtocol.BuildPacket(EnipProtocol.CmdUnregisterSession, SessionHandle, 0, 0, []));

    /// <summary>UDP ListIdentity 发现（单播到指定端点）；超时无应答返回 null。</summary>
    public static async Task<EnipIdentityInfo?> ListIdentityAsync(IPEndPoint endpoint, TimeSpan timeout)
    {
        using var udp = new UdpClient();
        await udp.SendAsync(EnipProtocol.BuildPacket(EnipProtocol.CmdListIdentity, 0, 0, 0x01, []), endpoint);
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            UdpReceiveResult reply = await udp.ReceiveAsync(cts.Token);
            return ParseIdentityItem(reply.Buffer);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public void Dispose() => _tcp.Dispose();

    // ---------- 内部 ----------

    private static byte CipStatus(byte[] cip)
        => cip.Length >= 3 ? cip[2] : throw new Exception("CIP 应答长度不足");

    /// <summary>提取 CIP 数据 item 副本（async 方法内不能持有 span 局部变量，经同步助手转数组）。</summary>
    private static byte[]? ExtractCip(byte[] payload)
        => EnipProtocol.TryExtractCipMessage(payload, out var span) ? span.ToArray() : null;

    /// <summary>组装 service + Symbol 类路径（CLASS8 0x64 + ANSI_EXT 0x91，奇数名补 1 字节）+ 数据的完整 CIP 请求。</summary>
    private static byte[] BuildCipRequest(byte service, string symbol, params byte[] data)
    {
        byte[] nameBytes = Encoding.ASCII.GetBytes(symbol);
        byte[] path = new byte[4 + nameBytes.Length + (nameBytes.Length % 2)];
        path[0] = 0x20;
        path[1] = 0x64;
        path[2] = 0x91;
        path[3] = (byte)nameBytes.Length;
        nameBytes.CopyTo(path, 4);
        var req = new byte[2 + path.Length + data.Length];
        req[0] = service;
        req[1] = (byte)(path.Length / 2);
        path.CopyTo(req, 2);
        data.CopyTo(req, 2 + path.Length);
        return req;
    }

    /// <summary>从 ListIdentity 应答报文解析身份 item（字段偏移对照 EnipProtocol.BuildIdentityItem）。</summary>
    private static EnipIdentityInfo? ParseIdentityItem(byte[] packet)
    {
        if (!EnipProtocol.TryParseHeader(packet, out EnipHeader header)
            || header.Command != EnipProtocol.CmdListIdentity
            || header.Status != EnipProtocol.StatusSuccess
            || header.Length < 6
            || packet.Length < EnipProtocol.HeaderLength + 6)
        {
            return null;
        }
        byte[] p = packet[EnipProtocol.HeaderLength..];
        ushort itemType = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(2));
        ushort itemLen = BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(4));
        // 封装版本(2) + sockaddr_in(16) + vendor/devType/prodCode(6) + revision(2) + status(2) + serial(4) + 名称长度(1) + 名称 + state(1)
        if (itemType != EnipProtocol.ItemIdentity || itemLen < 33 || 6 + itemLen > p.Length)
        {
            return null;
        }
        ReadOnlySpan<byte> item = p.AsSpan(6, itemLen);
        int nameLen = item[32];
        if (33 + nameLen + 1 > itemLen)
        {
            return null;
        }
        return new EnipIdentityInfo(
            BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(18, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(20, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(22, 2)),
            item[24],
            item[25],
            BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(26, 2)),
            BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(28, 4)),
            Encoding.ASCII.GetString(item.Slice(33, nameLen)),
            item[33 + nameLen]);
    }

    private Task SendPacketAsync(byte[] packet) => _stream.WriteAsync(packet).AsTask();

    private async Task<(EnipHeader, byte[])> ReceivePacketAsync()
    {
        byte[] headerBuf = await ReadExactAsync(EnipProtocol.HeaderLength);
        if (!EnipProtocol.TryParseHeader(headerBuf, out EnipHeader header))
        {
            throw new Exception("封装头解析失败");
        }
        byte[] payload = header.Length > 0 ? await ReadExactAsync(header.Length) : [];
        return (header, payload);
    }

    private async Task<byte[]> ReadExactAsync(int count)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int n;
            try
            {
                n = await _stream.ReadAsync(buffer.AsMemory(read, count - read), timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new Exception("应答超时（5 秒）");
            }
            if (n == 0)
            {
                throw new Exception("连接被服务端断开（可能被空闲超时踢除）");
            }
            read += n;
        }
        return buffer;
    }
}
