using System.Net;
using System.Net.Sockets;
using System.Text;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Enip;
using Xunit;

namespace PLCSimulator.Core.Tests;

/// <summary>
/// EtherNet/IP 通道测试：封装头/CPF/CIP 路径与值编解码纯函数单测 +
/// 裸 TcpClient/UdpClient 手写最小 CIP 客户端的端到端集成（会话、符号读写、错误、ListIdentity）。
/// </summary>
public class EnipChannelTests
{
    // ---------- 封装层 ----------

    [Fact]
    public void Header_RoundTrips()
    {
        byte[] payload = [0xAA, 0xBB, 0xCC];
        byte[] packet = EnipProtocol.BuildPacket(EnipProtocol.CmdSendRRData, 0x12345678, 0x650, 0x0102030405060708UL, payload);
        Assert.Equal(24 + 3, packet.Length);
        Assert.True(EnipProtocol.TryParseHeader(packet, out EnipHeader header));
        Assert.Equal(EnipProtocol.CmdSendRRData, header.Command);
        Assert.Equal((ushort)3, header.Length);
        Assert.Equal(0x12345678u, header.SessionHandle);
        Assert.Equal(0x650u, header.Status);
        Assert.Equal(0x0102030405060708UL, header.Context);
    }

    [Fact]
    public void SendDataPayload_WrapsAndExtractsCip()
    {
        byte[] cip = [0x01, 0x00, 0x2E, 0x20];
        byte[] payload = EnipProtocol.BuildSendDataPayload(cip);
        Assert.True(EnipProtocol.TryExtractCipMessage(payload, out var extracted));
        Assert.Equal(cip, extracted.ToArray());
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x01 })] // 不足 8 字节
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 1, 0, 0xB2, 0, 9, 0 })] // item 长度越界
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 1, 0, 0x00, 0, 0, 0 })] // 只有空地址 item，无数据 item
    public void ExtractCipMessage_RejectsMalformed(byte[] payload)
    {
        Assert.False(EnipProtocol.TryExtractCipMessage(payload, out _));
    }

    // ---------- CIP 请求拆分 ----------

    [Fact]
    public void CipRequest_SplitsServicePathData()
    {
        byte[] msg = [0x02, 0x04, 0x20, 0x64, 0x91, 0x04, 0x48, 0x52, 0x31, 0x30, 0x11, 0x22];
        Assert.True(EnipProtocol.TryParseCipRequest(msg, out byte svc, out var path, out var data, out _));
        Assert.Equal(0x02, svc);
        Assert.Equal(8, path.Length);
        Assert.Equal(2, data.Length);
    }

    [Fact]
    public void CipRequest_PathSizeTooLarge_Fails()
    {
        byte[] msg = [0x01, 0x09, 0x20, 0x64];
        Assert.False(EnipProtocol.TryParseCipRequest(msg, out _, out _, out _, out byte err));
        Assert.Equal(EnipProtocol.CipPathSizeInvalid, err);
    }

    // ---------- 路径解码与符号解析 ----------

    // 默认端口名快照（未自定义即规范名 X/Y/IR/HR）
    private static readonly CommPointAreas DefaultAreas = new(0, 0, 0, 0);

    [Theory]
    [InlineData("HR0", EnipSymbolArea.Hr, 0)]
    [InlineData("HR12", EnipSymbolArea.Hr, 12)]
    [InlineData("X0", EnipSymbolArea.Input, 0)]
    [InlineData("IR7", EnipSymbolArea.Ir, 7)]
    [InlineData("Y3", EnipSymbolArea.Output, 3)]
    public void SymbolPath_RoundTrips(string name, EnipSymbolArea area, int index)
    {
        byte[] path = BuildSymbolPath(name);
        Assert.True(EnipProtocol.TryDecodePath(DefaultAreas, path, out EnipTarget target, out byte err), $"err=0x{err:X2}");
        Assert.Equal(EnipProtocol.CipSuccess, err);
        Assert.Equal(EnipTargetKind.Symbol, target.Kind);
        Assert.Equal(area, target.Area);
        Assert.Equal(index, target.Index);
    }

    [Fact]
    public void SymbolPath_ResolvesCustomPortNames()
    {
        var areas = new CommPointAreas(2, 2, 2, 2) { InputName = "DI", OutputName = "DO", IrName = "A", HrName = "H" };
        Assert.True(EnipProtocol.TryDecodePath(areas, BuildSymbolPath("DI1"), out EnipTarget di, out _));
        Assert.Equal((EnipSymbolArea.Input, 1), (di.Area, di.Index));
        Assert.True(EnipProtocol.TryDecodePath(areas, BuildSymbolPath("H5"), out EnipTarget h5, out _));
        Assert.Equal((EnipSymbolArea.Hr, 5), (h5.Area, h5.Index));
        // 自定义后规范名不再解析（与 MQTT topic/OPC UA NodeId 约定一致），回 0x16
        Assert.False(EnipProtocol.TryDecodePath(areas, BuildSymbolPath("HR5"), out _, out byte err));
        Assert.Equal(EnipProtocol.CipObjectDoesNotExist, err);
    }

    [Fact]
    public void IdentityPath_Decodes()
    {
        // GetAttributesAll：类1 实例1，无属性段
        Assert.True(EnipProtocol.TryDecodePath(DefaultAreas, [0x20, 0x01, 0x24, 0x01], out EnipTarget all, out _));
        Assert.Equal(EnipTargetKind.Identity, all.Kind);
        Assert.Equal((byte)0, all.IdentityAttribute);
        // GetAttributeSingle 属性 7（ATTR8 0x30,0x07）；16-bit 形式（0x31,0x00,0x07,0x00）同样接受
        Assert.True(EnipProtocol.TryDecodePath(DefaultAreas, [0x20, 0x01, 0x24, 0x01, 0x30, 0x07], out EnipTarget single, out _));
        Assert.Equal((byte)7, single.IdentityAttribute);
        Assert.True(EnipProtocol.TryDecodePath(DefaultAreas, [0x21, 0x00, 0x01, 0x00, 0x25, 0x00, 0x01, 0x00, 0x31, 0x00, 0x07, 0x00], out EnipTarget wide, out _));
        Assert.Equal((byte)7, wide.IdentityAttribute);
        // 实例 2 不存在
        Assert.False(EnipProtocol.TryDecodePath(DefaultAreas, [0x20, 0x01, 0x24, 0x02], out _, out byte err));
        Assert.Equal(EnipProtocol.CipObjectDoesNotExist, err);
    }

    [Fact]
    public void Path_RejectsBadSegments()
    {
        Assert.False(EnipProtocol.TryDecodePath(DefaultAreas, [0x91, 0x02, 0x48, 0x52], out _, out byte e1)); // 首段非类段
        Assert.Equal(EnipProtocol.CipPathSegmentError, e1);
        Assert.False(EnipProtocol.TryDecodePath(DefaultAreas, [0x20, 0x64, 0x24, 0x01], out _, out byte e2)); // Symbol 类后非 0x91
        Assert.Equal(EnipProtocol.CipPathSegmentError, e2);
        Assert.False(EnipProtocol.TryDecodePath(DefaultAreas, [0x20, 0x67], out _, out byte e3)); // 不支持的类
        Assert.Equal(EnipProtocol.CipPathDestinationUnknown, e3);
        Assert.False(EnipProtocol.TryDecodePath(DefaultAreas, BuildSymbolPath("FOO"), out _, out byte e4)); // 未知符号名
        Assert.Equal(EnipProtocol.CipObjectDoesNotExist, e4);
    }

    [Theory]
    [InlineData("hr7", EnipSymbolArea.Hr, 7)]
    [InlineData("IR005", EnipSymbolArea.Ir, 5)]
    [InlineData(" X1 ", EnipSymbolArea.Input, 1)]
    [InlineData("X")]
    [InlineData("HR")]
    [InlineData("M100")]
    [InlineData("HR1a")]
    [InlineData("HR-1")]
    public void ResolveSymbol_ParsesNames(string name, params object[] expected)
    {
        bool ok = EnipProtocol.TryResolveSymbol(DefaultAreas, name, out EnipSymbolArea area, out int index);
        if (expected.Length == 0)
        {
            Assert.False(ok);
        }
        else
        {
            Assert.True(ok);
            Assert.Equal((EnipSymbolArea)expected[0], area);
            Assert.Equal((int)expected[1], index);
        }
    }

    // ---------- 值编解码 ----------

    [Fact]
    public void SymbolReadData_CarriesTypeHeader()
    {
        Assert.Equal([0xC2, 0x00, 0x01], EnipProtocol.BuildSymbolReadData(EnipSymbolArea.Output, true, 0));
        Assert.Equal([0xC7, 0x00, 0xD2, 0x04], EnipProtocol.BuildSymbolReadData(EnipSymbolArea.Hr, false, 1234));
    }

    [Theory]
    [InlineData(new byte[] { 0x01 }, EnipSymbolArea.Output, 1, 0)] // 裸 BOOL
    [InlineData(new byte[] { 0xC2, 0x00, 0x00 }, EnipSymbolArea.Output, 0, 0)] // 带类型头 BOOL
    [InlineData(new byte[] { 0x78, 0x56 }, EnipSymbolArea.Hr, 0, 0x5678)] // 裸 UINT
    [InlineData(new byte[] { 0xC7, 0x00, 0x78, 0x56 }, EnipSymbolArea.Hr, 0, 0x5678)] // 带类型头 UINT
    public void WriteValue_AcceptsRawAndTyped(byte[] data, EnipSymbolArea area, int expectBit, int expectWord)
    {
        Assert.True(EnipProtocol.TryParseWriteValue(data, area, out bool bit, out ushort word, out _));
        Assert.Equal(expectBit == 1, bit);
        Assert.Equal((ushort)expectWord, word);
    }

    [Theory]
    [InlineData(new byte[] { 0x02 }, EnipSymbolArea.Output, EnipProtocol.CipInvalidParameter)] // BOOL 非 0/1
    [InlineData(new byte[] { 0x00 }, EnipSymbolArea.Hr, EnipProtocol.CipNotEnoughData)] // UINT 只给 1 字节
    [InlineData(new byte[] { 0x01, 0x00, 0x00, 0x00 }, EnipSymbolArea.Output, EnipProtocol.CipTooMuchData)] // 超长
    [InlineData(new byte[] { 0xC4, 0x00, 0x01, 0x00 }, EnipSymbolArea.Hr, EnipProtocol.CipInvalidParameter)] // 类型头 INT≠UINT
    public void WriteValue_RejectsInvalid(byte[] data, EnipSymbolArea area, byte expectedError)
    {
        Assert.False(EnipProtocol.TryParseWriteValue(data, area, out _, out _, out byte err));
        Assert.Equal(expectedError, err);
    }

    // ---------- Identity 报文 ----------

    [Fact]
    public void ListIdentityResponse_CarriesIdentityItem()
    {
        var info = new EnipIdentityInfo(0x01D7, 14, 1, 1, 2, 0, 0x504C4353, "PLCSimulator", 0xFF);
        byte[] packet = EnipProtocol.BuildListIdentityResponse(info, IPAddress.Parse("192.168.1.10"), 44818, 0x42);
        Assert.True(EnipProtocol.TryParseHeader(packet, out EnipHeader header));
        Assert.Equal(EnipProtocol.CmdListIdentity, header.Command);
        Assert.Equal(0x42UL, header.Context);

        byte[] p = packet[24..];
        Assert.Equal(1, EnipProtocol.ReadUInt16(p)); // ItemCount
        Assert.Equal(EnipProtocol.ItemIdentity, EnipProtocol.ReadUInt16(p[2..]));
        int itemLen = EnipProtocol.ReadUInt16(p[4..]);
        Assert.Equal(p.Length - 6, itemLen);
        ReadOnlySpan<byte> item = p[6..];
        Assert.Equal(1, EnipProtocol.ReadUInt16(item)); // 封装版本
        Assert.Equal([0x00, 0x02], item.Slice(2, 2).ToArray()); // sin_family BE = AF_INET
        Assert.Equal([(byte)0xAF, (byte)0x12], item.Slice(4, 2).ToArray()); // 44818=0xAF12 大端
        Assert.Equal([192, 168, 1, 10], item.Slice(6, 4).ToArray()); // sin_addr
        Assert.Equal(0x01D7, EnipProtocol.ReadUInt16(item.Slice(18, 2)));
        Assert.Equal(14, EnipProtocol.ReadUInt16(item.Slice(20, 2)));
        Assert.Equal(0x504C4353u, BinaryPrimitivesReadU32(item.Slice(28, 4)));
        Assert.Equal(12, item[32]); // 产品名长度
        Assert.Equal("PLCSimulator", Encoding.ASCII.GetString(item.Slice(33, 12)));
        Assert.Equal(0xFF, item[33 + 12]); // 名称后直接是状态字节（不补位）
        Assert.Equal(33 + 12 + 1, item.Length);
    }

    [Fact]
    public void IdentityAttributesAll_And_Single()
    {
        var info = new EnipIdentityInfo(0x11, 0x22, 0x33, 4, 5, 0x66, 0x778899AA, "Sim", 0x01);
        byte[] all = EnipProtocol.BuildIdentityAttributesAll(info);
        Assert.Equal(0x11, EnipProtocol.ReadUInt16(all));
        Assert.Equal(0x22, EnipProtocol.ReadUInt16(all[2..]));
        Assert.Equal(0x33, EnipProtocol.ReadUInt16(all[4..]));
        Assert.Equal(3, EnipProtocol.ReadUInt16(all[6..])); // Revision 为 STRING："4.5"
        Assert.Equal("4.5", Encoding.ASCII.GetString(all[8..11]));
        Assert.Equal(0x66, EnipProtocol.ReadUInt16(all[12..])); // 补齐 1 字节后为状态 WORD
        Assert.Equal(0x778899AAu, BinaryPrimitivesReadU32(all[14..]));
        Assert.Equal(3, EnipProtocol.ReadUInt16(all[18..])); // STRING 长度
        Assert.Equal("Sim", Encoding.ASCII.GetString(all[20..23]));
        Assert.Equal(0x01, all[^1]); // 补齐 1 字节填充后为状态

        Assert.True(EnipProtocol.TryBuildIdentityAttribute(info, 1, out byte[] vendor));
        Assert.Equal([0x11, 0x00], vendor);
        Assert.True(EnipProtocol.TryBuildIdentityAttribute(info, 4, out byte[] rev));
        Assert.Equal(3, EnipProtocol.ReadUInt16(rev));
        Assert.Equal("4.5", Encoding.ASCII.GetString(rev[2..5]));
        Assert.True(EnipProtocol.TryBuildIdentityAttribute(info, 7, out byte[] name));
        Assert.Equal("Sim", Encoding.ASCII.GetString(name[2..5]));
        Assert.False(EnipProtocol.TryBuildIdentityAttribute(info, 9, out _));
    }

    // ---------- 端到端（裸 socket 手写最小 CIP 客户端） ----------

    [Fact]
    public async Task Channel_ExplicitMessaging_ReadWriteErrors_And_Discovery()
    {
        var store = new PlcDataStore();
        store.WriteRegister(0, 1234);
        store.WriteDiscreteInput(1, true);
        var channel = new EnipChannel(store, new EnipChannelOptions
        {
            Port = 0,
            ListenLocalOnly = true,
            Areas = new CommPointAreas(2, 2, 2, 2),
        });
        await channel.StartAsync();
        Assert.True(channel.IsRunning);
        int port = channel.Port;

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            NetworkStream stream = tcp.GetStream();

            // RegisterSession
            await SendAsync(stream, EnipProtocol.BuildPacket(
                EnipProtocol.CmdRegisterSession, 0, 0, 0, [0x01, 0x00, 0x00, 0x00]));
            (EnipHeader regReply, byte[] regPayload) = await ReceiveAsync(stream);
            Assert.Equal(EnipProtocol.CmdRegisterSession, regReply.Command);
            Assert.Equal(EnipProtocol.StatusSuccess, regReply.Status);
            Assert.NotEqual(0u, regReply.SessionHandle);
            Assert.Equal([0x01, 0x00, 0x00, 0x00], regPayload);
            uint session = regReply.SessionHandle;

            // Read HR0 → UINT 1234
            byte[] cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcRead, "HR0", 0x01, 0x00));
            AssertCipReply(cipReply, EnipProtocol.SvcRead, EnipProtocol.CipSuccess);
            Assert.Equal([0xC7, 0x00, 0xD2, 0x04], cipReply[4..]);

            // Write HR0 = 0x5678 → 成功且落库
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcWrite, "HR0", 0x78, 0x56));
            AssertCipReply(cipReply, EnipProtocol.SvcWrite, EnipProtocol.CipSuccess);
            Assert.Empty(cipReply[4..]);
            Assert.Equal(0x5678, store.ReadHoldingRegisters(0, 1)[0]);

            // GetAttributesAll X1（离散输入只读区，可读，无元素数字段）→ BOOL true
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcRead, "X1"));
            AssertCipReply(cipReply, EnipProtocol.SvcRead, EnipProtocol.CipSuccess);
            Assert.Equal([0xC2, 0x00, 0x01], cipReply[4..]);

            // Write Y1 → 成功
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcWrite, "Y1", 0x01));
            AssertCipReply(cipReply, EnipProtocol.SvcWrite, EnipProtocol.CipSuccess);
            Assert.True(store.ReadCoils(1, 1)[0]);

            // 错误路径：写只读 X0 → 0x08；越界 IR99 → 0x05；未知符号 FOO → 0x16；UINT 写缺字节 → 0x13；BOOL 非 0/1 → 0x20
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcWrite, "X0", 0x01));
            Assert.Equal(EnipProtocol.CipServiceNotSupported, cipReply[2]);
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcRead, "IR99", 0x01, 0x00));
            Assert.Equal(EnipProtocol.CipPathDestinationUnknown, cipReply[2]);
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcRead, "FOO", 0x01, 0x00));
            Assert.Equal(EnipProtocol.CipObjectDoesNotExist, cipReply[2]);
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcWrite, "HR1", 0x02));
            Assert.Equal(EnipProtocol.CipNotEnoughData, cipReply[2]);
            cipReply = await SendCipAsync(stream, session,
                SymbolRequest(EnipProtocol.SvcWrite, "Y0", 0x02));
            Assert.Equal(EnipProtocol.CipInvalidParameter, cipReply[2]);
            Assert.True(channel.ErrorCount >= 5);

            // Identity 对象：GetAttributeSingle 属性 7 = 产品名（类1 实例1 属性7，3 字路径）
            cipReply = await SendCipAsync(stream, session,
                [EnipProtocol.SvcGetAttributeSingle, 0x03, 0x20, 0x01, 0x24, 0x01, 0x30, 0x07]);
            AssertCipReply(cipReply, EnipProtocol.SvcGetAttributeSingle, EnipProtocol.CipSuccess);
            Assert.Equal("PLCSimulator", Encoding.ASCII.GetString(cipReply[6..18]));

            // UnregisterSession（规范无应答）后旧句柄失效：再发 SendRRData → 封装状态 0x650、无载荷
            await SendAsync(stream, EnipProtocol.BuildPacket(EnipProtocol.CmdUnregisterSession, session, 0, 0, []));
            await SendAsync(stream, EnipProtocol.BuildPacket(EnipProtocol.CmdSendRRData, session, 0, 0,
                EnipProtocol.BuildSendDataPayload(SymbolRequest(EnipProtocol.SvcRead, "HR0", 0x01, 0x00))));
            (EnipHeader invalidReply, byte[] invalidPayload) = await ReceiveAsync(stream);
            Assert.Equal(EnipProtocol.CmdSendRRData, invalidReply.Command);
            Assert.Equal(EnipProtocol.StatusInvalidSession, invalidReply.Status);
            Assert.Empty(invalidPayload);
        }
        finally
        {
            await channel.StopAsync();
        }
        Assert.False(channel.IsRunning);
    }

    [Fact]
    public async Task Channel_RespondsToListIdentity_OverUdp()
    {
        var channel = new EnipChannel(new PlcDataStore(), new EnipChannelOptions
        {
            Port = 0,
            ListenLocalOnly = true,
            Areas = new CommPointAreas(1, 1, 1, 1),
        });
        await channel.StartAsync();
        try
        {
            using var udp = new UdpClient();
            byte[] request = EnipProtocol.BuildPacket(EnipProtocol.CmdListIdentity, 0, 0, 0x77, []);
            await udp.SendAsync(request, new IPEndPoint(IPAddress.Loopback, channel.Port));
            UdpReceiveResult reply = await udp.ReceiveAsync();
            Assert.True(EnipProtocol.TryParseHeader(reply.Buffer, out EnipHeader header));
            Assert.Equal(EnipProtocol.CmdListIdentity, header.Command);
            Assert.Equal(0x77UL, header.Context);
            Assert.Contains("PLCSimulator", Encoding.ASCII.GetString(reply.Buffer));
        }
        finally
        {
            await channel.StopAsync();
        }
    }

    // ---------- 测试辅助 ----------

    /// <summary>组装完整 CIP 符号请求：service + pathSize + 路径 + 数据。</summary>
    private static byte[] SymbolRequest(byte service, string name, params byte[] data)
    {
        byte[] path = BuildSymbolPath(name);
        var req = new byte[2 + path.Length + data.Length];
        req[0] = service;
        req[1] = (byte)(path.Length / 2);
        path.CopyTo(req, 2);
        data.CopyTo(req, 2 + path.Length);
        return req;
    }

    /// <summary>组装 Symbol 类路径字节串：CLASS8(0x20,0x64) + ANSI_EXT(0x91,len,name[,奇数补位])。</summary>
    private static byte[] BuildSymbolPath(string name)
    {
        byte[] chars = Encoding.ASCII.GetBytes(name);
        var path = new byte[4 + chars.Length + (chars.Length % 2)];
        path[0] = 0x20;
        path[1] = 0x64;
        path[2] = 0x91;
        path[3] = (byte)chars.Length;
        chars.CopyTo(path, 4);
        return path;
    }

    private static void AssertCipReply(byte[] reply, byte service, byte status)
    {
        Assert.True(reply.Length >= 4);
        Assert.Equal(service | 0x80, reply[0]);
        Assert.Equal(status, reply[2]);
    }

    private static async Task SendAsync(NetworkStream stream, byte[] packet) => await stream.WriteAsync(packet);

    private static async Task<byte[]> SendCipAsync(NetworkStream stream, uint session, byte[] cipRequest)
    {
        await SendAsync(stream, EnipProtocol.BuildPacket(
            EnipProtocol.CmdSendRRData, session, 0, 0, EnipProtocol.BuildSendDataPayload(cipRequest)));
        (_, byte[] payload) = await ReceiveAsync(stream);
        byte[]? cip = ExtractCip(payload);
        Assert.NotNull(cip);
        return cip!;
    }

    /// <summary>提取 CIP 数据 item 副本（async 方法内不能持有 span 局部变量）。</summary>
    private static byte[]? ExtractCip(byte[] payload)
    {
        return EnipProtocol.TryExtractCipMessage(payload, out var span) ? span.ToArray() : null;
    }

    private static async Task<(EnipHeader, byte[])> ReceiveAsync(NetworkStream stream)
    {
        byte[] headerBuf = await ReadExactAsync(stream, EnipProtocol.HeaderLength);
        Assert.True(EnipProtocol.TryParseHeader(headerBuf, out EnipHeader header));
        byte[] payload = header.Length > 0 ? await ReadExactAsync(stream, header.Length) : [];
        return (header, payload);
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int n = await stream.ReadAsync(buffer.AsMemory(read, count - read), timeout.Token);
            Assert.NotEqual(0, n);
            read += n;
        }
        return buffer;
    }

    private static uint BinaryPrimitivesReadU32(ReadOnlySpan<byte> s) =>
        (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));
}
