using System.Net;
using System.Net.Sockets;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;
using PLCSimulator.Core.Modbus;
using Xunit;

namespace PLCSimulator.Core.Tests;

public class TcpIntegrationTests
{
    private static async Task<(TcpServer Server, int Port)> StartServerAsync(
        PlcDataStore? store = null,
        TcpServerOptions? options = null)
    {
        var server = new TcpServer(store ?? new PlcDataStore(), options);
        await server.StartAsync();
        return (server, server.Port);
    }

    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, count - read), ct);
            Assert.True(n > 0, "连接被对端关闭");
            read += n;
        }
        return buffer;
    }

    /// <summary>发送 MBAP 请求并读取响应，校验事务 ID 与 UnitId 回显。</summary>
    private static async Task<byte[]> RoundTripAsync(
        NetworkStream stream, ushort tid, byte unitId, byte[] pdu, CancellationToken ct)
    {
        await stream.WriteAsync(Frames.BuildFrame(tid, unitId, pdu), ct);

        byte[] header = await ReadExactAsync(stream, Frames.MbapLength, ct);
        Assert.True(Frames.TryParseMbap(header, out MbapHeader mbap));
        Assert.Equal(tid, mbap.TransactionId);
        Assert.Equal(unitId, mbap.UnitId);

        int pduLength = mbap.Length - 1;
        byte[] responsePdu = await ReadExactAsync(stream, pduLength, ct);
        return responsePdu;
    }

    private static byte[] U16(params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            bytes[i * 2] = (byte)(values[i] >> 8);
            bytes[i * 2 + 1] = (byte)values[i];
        }
        return bytes;
    }

    [Fact]
    public async Task FullChain_EightFunctionCodes()
    {
        var store = new PlcDataStore();
        (TcpServer server, int port) = await StartServerAsync(store);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            // 06 写单个保持寄存器
            byte[] resp = await RoundTripAsync(stream, 1, 0x01, [0x06, .. U16(100, 0x1234)], cts.Token);
            Assert.Equal([0x06, .. U16(100, 0x1234)], resp);

            // 03 读保持寄存器（回读 06 的写入）
            resp = await RoundTripAsync(stream, 2, 0x01, [0x03, .. U16(100, 1)], cts.Token);
            Assert.Equal([0x03, 0x02, 0x12, 0x34], resp);

            // 05 写单个线圈
            resp = await RoundTripAsync(stream, 3, 0x01, [0x05, .. U16(5, 0xFF00)], cts.Token);
            Assert.Equal([0x05, .. U16(5, 0xFF00)], resp);

            // 01 读线圈（回读 05 的写入）
            resp = await RoundTripAsync(stream, 4, 0x01, [0x01, .. U16(5, 1)], cts.Token);
            Assert.Equal([0x01, 0x01, 0x01], resp);

            // 0F 写多个线圈
            resp = await RoundTripAsync(stream, 5, 0x01, [0x0F, .. U16(10, 3), 0x01, 0b101], cts.Token);
            Assert.Equal([0x0F, .. U16(10, 3)], resp);

            // 01 回读多个线圈
            resp = await RoundTripAsync(stream, 6, 0x01, [0x01, .. U16(10, 3)], cts.Token);
            Assert.Equal([0x01, 0x01, 0b101], resp);

            // 10 写多个保持寄存器
            resp = await RoundTripAsync(stream, 7, 0x01, [0x10, .. U16(200, 2), 0x04, .. U16(0x1111, 0x2222)], cts.Token);
            Assert.Equal([0x10, .. U16(200, 2)], resp);

            // 03 回读多个寄存器
            resp = await RoundTripAsync(stream, 8, 0x01, [0x03, .. U16(200, 2)], cts.Token);
            Assert.Equal([0x03, 0x04, 0x11, 0x11, 0x22, 0x22], resp);

            // 02 读离散输入（只读区默认全 0）
            resp = await RoundTripAsync(stream, 9, 0x01, [0x02, .. U16(0, 16)], cts.Token);
            Assert.Equal([0x02, 0x02, 0x00, 0x00], resp);

            // 04 读输入寄存器（只读区默认全 0）
            resp = await RoundTripAsync(stream, 10, 0x01, [0x04, .. U16(0, 1)], cts.Token);
            Assert.Equal([0x04, 0x02, 0x00, 0x00], resp);

            // 报文日志：10 组请求-响应，环形缓冲按序记录
            TrafficLogEntry[] entries = server.Log.Snapshot();
            Assert.Equal(20, entries.Length);
            for (int i = 0; i < entries.Length; i += 2)
            {
                Assert.Equal(TrafficDirection.Rx, entries[i].Direction);
                Assert.Equal(TrafficDirection.Tx, entries[i + 1].Direction);
            }
            Assert.Equal(10, server.Log.RxCount);
            Assert.Equal(10, server.Log.TxCount);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task ExceptionResponse_QuantityZero_Returns03()
    {
        (TcpServer server, int port) = await StartServerAsync();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            byte[] resp = await RoundTripAsync(stream, 0x77, 0x01, [0x03, .. U16(0, 0)], cts.Token);

            Assert.Equal([0x83, 0x03], resp);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task ExceptionResponse_AddressBeyondArea_Returns02()
    {
        (TcpServer server, int port) = await StartServerAsync();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            byte[] resp = await RoundTripAsync(stream, 0x11, 0x01, [0x03, .. U16(65530, 10)], cts.Token);

            Assert.Equal([0x83, 0x02], resp);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task MultipleClients_ConcurrentAccess()
    {
        var store = new PlcDataStore();
        (TcpServer server, int port) = await StartServerAsync(store);
        try
        {
            using var client1 = new TcpClient();
            using var client2 = new TcpClient();
            await client1.ConnectAsync(IPAddress.Loopback, port);
            await client2.ConnectAsync(IPAddress.Loopback, port);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task<byte[]> t1 = RoundTripAsync(client1.GetStream(), 1, 0x01, [0x06, .. U16(50, 0xAAAA)], cts.Token);
            Task<byte[]> t2 = RoundTripAsync(client2.GetStream(), 2, 0x01, [0x03, .. U16(0, 1)], cts.Token);
            byte[][] results = await Task.WhenAll(t1, t2);

            Assert.Equal([0x06, .. U16(50, 0xAAAA)], results[0]);
            Assert.Equal([0x03, 0x02, 0x00, 0x00], results[1]);
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task UnitIdFilter_NonMatchingUnitId_NoResponse()
    {
        (TcpServer server, int port) = await StartServerAsync(
            options: new TcpServerOptions { UnitIdFilter = 2 });
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();

            await stream.WriteAsync(Frames.BuildFrame(1, 0x01, [0x03, .. U16(0, 1)]));
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            // UnitId 不匹配 → 不响应，读取应超时
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ReadExactAsync(stream, 7, cts.Token));

            // 匹配的 UnitId 正常响应
            using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            byte[] resp = await RoundTripAsync(stream, 2, 0x02, [0x03, .. U16(0, 1)], cts2.Token);
            Assert.Equal([0x03, 0x02, 0x00, 0x00], resp);
        }
        finally
        {
            await server.StopAsync();
        }
    }
}
