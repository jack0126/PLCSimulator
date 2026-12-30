using System.Net;
using System.Net.Sockets;
using Opc.Ua;
using Opc.Ua.Client;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.OpcUa;
using Xunit;

// 测试有意使用参考栈的同步便捷 API（Read/Write/SelectEndpoint/Session.Create），抑制过时告警
#pragma warning disable CS0618

namespace PLCSimulator.Core.Tests;

/// <summary>OPC UA 固定约定地址空间：纯映射函数单测 + 真实客户端端到端（读、写、只读拒绝、外部变更同步）。</summary>
public class OpcUaChannelTests
{
    // 默认端口名快照（未自定义即规范名 X/Y/IR/HR）
    private static readonly PLCSimulator.Core.Communication.CommPointAreas DefaultAreas = new(0, 0, 0, 0);

    // ---------- OpcUaAddressSpace 纯函数 ----------

    [Theory]
    [InlineData(DataArea.DiscreteInput, 0, "X00")]
    [InlineData(DataArea.Coil, 3, "Y03")]
    [InlineData(DataArea.InputRegister, 7, "IR07")]
    [InlineData(DataArea.HoldingRegister, 12, "HR12")]
    public void NodeIdText_RoundTrips(DataArea area, int index, string text)
    {
        Assert.Equal(text, OpcUaAddressSpace.NodeIdText(DefaultAreas, area, index));
        Assert.True(OpcUaAddressSpace.TryParseNodeIdText(DefaultAreas, text, out DataArea parsed, out int parsedIndex));
        Assert.Equal(area, parsed);
        Assert.Equal(index, parsedIndex);
    }

    [Fact]
    public void NodeIdText_UsesCustomPortName_ParseAcceptsBoth()
    {
        var areas = new PLCSimulator.Core.Communication.CommPointAreas(2, 2, 1, 2)
        {
            InputName = "DI", OutputName = "DO", IrName = "A", HrName = "H",
        };
        Assert.Equal("DI03", OpcUaAddressSpace.NodeIdText(areas, DataArea.DiscreteInput, 3));
        Assert.Equal("H12", OpcUaAddressSpace.NodeIdText(areas, DataArea.HoldingRegister, 12));
        // 自定义名与规范名、补零与不补零均可解析
        Assert.True(OpcUaAddressSpace.TryParseNodeIdText(areas, "DI03", out DataArea a, out int i));
        Assert.Equal((DataArea.DiscreteInput, 3), (a, i));
        Assert.True(OpcUaAddressSpace.TryParseNodeIdText(areas, "X3", out DataArea b, out int j));
        Assert.Equal((DataArea.DiscreteInput, 3), (b, j));
        Assert.True(OpcUaAddressSpace.TryParseNodeIdText(areas, "H12", out DataArea c, out int k));
        Assert.Equal((DataArea.HoldingRegister, 12), (c, k));
        Assert.True(OpcUaAddressSpace.TryParseNodeIdText(areas, "HR12", out DataArea d, out int m));
        Assert.Equal((DataArea.HoldingRegister, 12), (d, m));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Z1")]
    [InlineData("X")]
    [InlineData("X-1")]
    [InlineData("X1a")]
    public void TryParseNodeIdText_InvalidInputs_Rejected(string? text)
    {
        Assert.False(OpcUaAddressSpace.TryParseNodeIdText(DefaultAreas, text, out _, out _));
    }

    [Fact]
    public void Writability_MatchesModbusAndMqttConvention()
    {
        Assert.False(OpcUaAddressSpace.IsWritable(DataArea.DiscreteInput)); // X 只读
        Assert.True(OpcUaAddressSpace.IsWritable(DataArea.Coil));           // Y 可写
        Assert.False(OpcUaAddressSpace.IsWritable(DataArea.InputRegister)); // IR 只读
        Assert.True(OpcUaAddressSpace.IsWritable(DataArea.HoldingRegister));// HR 可写
        Assert.True(OpcUaAddressSpace.IsBitArea(DataArea.DiscreteInput));
        Assert.False(OpcUaAddressSpace.IsBitArea(DataArea.HoldingRegister));
    }

    // ---------- 端到端（内嵌服务器 + 真实 OPC UA 客户端） ----------

    [Fact]
    public async Task OpcUaChannel_EndToEnd_ReadWriteAndSync()
    {
        int port = GetFreePort();
        var store = new PlcDataStore();
        store.WriteRegister(0, 111);
        var channel = new OpcUaChannel(store, new OpcUaChannelOptions
        {
            Port = port,
            ListenLocalOnly = true,
            Areas = new Core.Communication.CommPointAreas(2, 2, 1, 2),
            PkiRootPath = Path.Combine(Path.GetTempPath(), "plcsimulator-ua-test"),
            SyncIntervalMs = 50,
        });
        await channel.StartAsync();

        try
        {
            using ISession session = await ConnectClientAsync(port);
            ushort ns = (ushort)session.NamespaceUris.GetIndex(OpcUaAddressSpace.NamespaceUri);
            Assert.True(ns > 0, "自定义命名空间未注册");

            // 读初值：HR00=111（建节点时快照）
            Assert.Equal((ushort)111, ReadValue(session, new NodeId("HR00", ns)));

            // 客户端写 HR00 → 落库
            Assert.Equal(StatusCodes.Good, WriteValue(session, new NodeId("HR00", ns), (ushort)1234).Code);
            Assert.Equal([(ushort)1234], store.ReadHoldingRegisters(0, 1));
            Assert.Equal(1u, (uint)channel.WriteCount);

            // 客户端写 Y01 → 落库
            Assert.Equal(StatusCodes.Good, WriteValue(session, new NodeId("Y01", ns), true).Code);
            Assert.True(store.ReadCoils(1, 1)[0]);

            // 写只读区 X00 → BadNotWritable，计入拒绝数
            Assert.Equal(StatusCodes.BadNotWritable, WriteValue(session, new NodeId("X00", ns), true).Code);
            Assert.True(channel.WriteErrorCount >= 1);

            // 类型不符（HR 写字符串）→ BadTypeMismatch
            Assert.Equal(StatusCodes.BadTypeMismatch, WriteValue(session, new NodeId("HR01", ns), "oops").Code);

            // 外部（模拟 Modbus/面板）写 IR0 → 同步周期内节点值更新
            store.WriteInputRegister(0, 999);
            bool synced = false;
            for (int i = 0; i < 100 && !synced; i++)
            {
                await Task.Delay(50);
                synced = Equals((ushort)999, ReadValue(session, new NodeId("IR00", ns)));
            }
            Assert.True(synced);
        }
        finally
        {
            await channel.StopAsync();
        }
        Assert.False(channel.IsRunning);
    }

    /// <summary>读节点 Value 属性（原始 Read 服务，避开版本间便捷方法差异）。</summary>
    private static object? ReadValue(ISession session, NodeId nodeId)
    {
        session.Read(null, 0, TimestampsToReturn.Neither,
            new ReadValueIdCollection { new ReadValueId { NodeId = nodeId, AttributeId = Attributes.Value } },
            out DataValueCollection values, out _);
        return values[0].Value;
    }

    /// <summary>写节点 Value 属性，返回首个操作状态码。</summary>
    private static StatusCode WriteValue(ISession session, NodeId nodeId, object value)
    {
        session.Write(null, new WriteValueCollection
        {
            new WriteValue { NodeId = nodeId, AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) },
        }, out StatusCodeCollection results, out _);
        return results[0];
    }

    private static async Task<ISession> ConnectClientAsync(int port)
    {
        string pki = Path.Combine(Path.GetTempPath(), "plcsimulator-ua-test", "client");
        var config = new ApplicationConfiguration
        {
            ApplicationName = "plcsimulator-test-client",
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "own"),
                    SubjectName = "CN=PLCSimulatorTestClient",
                },
                TrustedPeerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "trusted"),
                },
                TrustedIssuerCertificates = new CertificateTrustList
                {
                    StoreType = CertificateStoreType.Directory,
                    StorePath = Path.Combine(pki, "issuer"),
                },
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 60000 },
        };
        await config.ValidateAsync(ApplicationType.Client);
        config.CertificateValidator.CertificateValidation += (_, e) => e.Accept = true;

        EndpointDescription endpoint = CoreClientUtils.SelectEndpoint(
            config, $"opc.tcp://127.0.0.1:{port}", false);
        var endpointConfiguration = EndpointConfiguration.Create(config);
        return await Session.Create(
            config, new ConfiguredEndpoint(null, endpoint, endpointConfiguration),
            updateBeforeConnect: false, checkDomain: false,
            sessionName: "plcsimulator-test", sessionTimeout: 60000,
            identity: new UserIdentity(new AnonymousIdentityToken()), preferredLocales: null);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
