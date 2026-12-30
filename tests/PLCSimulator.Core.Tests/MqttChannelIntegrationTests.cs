using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Mqtt;
using Xunit;

namespace PLCSimulator.Core.Tests;

/// <summary>
/// MQTT 通道端到端测试：用 MQTTnet 嵌入式 broker 验证遥测发布、写入指令订阅与错误计数
/// （仅测试用内嵌服务器，产品形态仍是"连接外部 broker 的 MQTT 客户端"）。
/// </summary>
public class MqttChannelIntegrationTests
{
    [Fact]
    public async Task MqttChannel_PublishesTelemetry_And_AppliesWriteCommands()
    {
        int port = GetFreePort();
        MqttFactory factory = new();
        MqttServer server = factory.CreateMqttServer(
            new MqttServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());

        var telemetry = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.InterceptingPublishAsync += args =>
        {
            if (args.ApplicationMessage.Topic == "t/telemetry")
            {
                telemetry.TrySetResult(Encoding.UTF8.GetString(args.ApplicationMessage.PayloadSegment));
            }
            return Task.CompletedTask;
        };
        await server.StartAsync();

        var store = new PlcDataStore();
        store.WriteDiscreteInput(0, true);
        var channel = new MqttChannel(store, new MqttChannelOptions
        {
            BrokerHost = "127.0.0.1",
            BrokerPort = port,
            ClientId = "plcsim-test",
            TopicPrefix = "t",
            PublishIntervalMs = 50,
            Areas = new Core.Communication.CommPointAreas(2, 2, 1, 2),
        });
        await channel.StartAsync();
        Assert.True(channel.IsConnected);

        // 遥测：收到含四区数组的 JSON，X0 为 true
        string json = await WithTimeout(telemetry.Task);
        using (JsonDocument doc = JsonDocument.Parse(json))
        {
            Assert.True(doc.RootElement.GetProperty("seq").GetInt64() >= 1);
            Assert.Equal(2, doc.RootElement.GetProperty("x").GetArrayLength());
            Assert.True(doc.RootElement.GetProperty("x")[0].GetBoolean());
            Assert.Equal(2, doc.RootElement.GetProperty("y").GetArrayLength());
            Assert.Equal(1, doc.RootElement.GetProperty("ir").GetArrayLength());
            Assert.Equal(2, doc.RootElement.GetProperty("hr").GetArrayLength());
        }

        // 订阅生效：write/y 单值 → Y1=true
        await InjectWriteAsync(server, "t/write/y", """{"addr":1,"value":true}""");
        await WaitUntil(() => store.ReadCoils(1, 1)[0]);

        // write/hr 多值 → HR0=7、HR1=8
        await InjectWriteAsync(server, "t/write/hr", """{"addr":0,"values":[7,8]}""");
        await WaitUntil(() => store.ReadHoldingRegisters(0, 2) is [7, 8]);

        // 非法载荷：计入写入错误，不抛异常、不改数据
        await InjectWriteAsync(server, "t/write/hr", "not json");
        await WaitUntil(() => channel.WriteErrorCount >= 1);
        Assert.Equal([7, 8], store.ReadHoldingRegisters(0, 2));

        await channel.StopAsync();
        Assert.False(channel.IsRunning);
        await server.StopAsync();
        server.Dispose();
    }

    [Fact]
    public async Task MqttChannel_BrokerUnreachable_StartFailsWithTimeout()
    {
        int port = GetFreePort(); // 不启动 broker，端口无人监听
        var channel = new MqttChannel(new PlcDataStore(), new MqttChannelOptions
        {
            BrokerHost = "127.0.0.1",
            BrokerPort = port,
            ConnectTimeoutMs = 1500,
        });

        await Assert.ThrowsAnyAsync<Exception>(() => channel.StartAsync());
        Assert.False(channel.IsRunning);
    }

    /// <summary>以 broker 注入方模拟上位机向写入指令 topic 发布 JSON 命令。</summary>
    private static Task InjectWriteAsync(MqttServer server, string topic, string json) =>
        server.InjectApplicationMessage(new InjectedMqttApplicationMessage(
            new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(Encoding.UTF8.GetBytes(json))
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .Build()));

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<T> WithTimeout<T>(Task<T> task)
    {
        Task finished = await Task.WhenAny(task, Task.Delay(8000));
        Assert.True(finished == task, "等待 MQTT 消息超时");
        return await task;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 160 && !condition(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(condition(), "等待条件超时");
    }
}
