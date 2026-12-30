using System.Net;
using System.Net.Sockets;
using System.Text;
using MQTTnet;
using MQTTnet.Client;
using PLCSimulator.Core.Mqtt;
using Xunit;

namespace PLCSimulator.Core.Tests;

/// <summary>内置 broker（EmbeddedMqttBroker）端到端测试：转发、重复启动拒绝、幂等停止、凭据校验与事件钩子。</summary>
public class EmbeddedMqttBrokerTests
{
    [Fact]
    public async Task EmbeddedMqttBroker_ForwardsMessages_BetweenTwoClients()
    {
        int port = GetFreePort();
        var broker = new EmbeddedMqttBroker();
        await broker.StartAsync(port, listenLocalOnly: true);
        Assert.True(broker.IsRunning);
        Assert.Equal(port, broker.Port);
        await Assert.ThrowsAsync<InvalidOperationException>(() => broker.StartAsync(port, listenLocalOnly: true));

        MqttFactory factory = new();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        IMqttClient sub = factory.CreateMqttClient();
        sub.ApplicationMessageReceivedAsync += e =>
        {
            received.TrySetResult(Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment));
            return Task.CompletedTask;
        };
        await sub.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port).WithClientId("sub").WithCleanSession().Build());
        await sub.SubscribeAsync("e2e/t");

        IMqttClient pub = factory.CreateMqttClient();
        await pub.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port).WithClientId("pub").WithCleanSession().Build());
        await pub.PublishAsync(new MqttApplicationMessageBuilder().WithTopic("e2e/t").WithPayload("hello").Build());

        Assert.Equal("hello", await WithTimeout(received.Task));

        sub.Dispose();
        pub.Dispose();
        await broker.StopAsync();
        Assert.False(broker.IsRunning);
        await broker.StopAsync(); // 幂等：重复停止不抛
    }

    [Fact]
    public async Task EmbeddedMqttBroker_ValidatesCredentials_And_FiresEvents()
    {
        int port = GetFreePort();
        var broker = new EmbeddedMqttBroker();
        int connected = 0, publishes = 0;
        broker.ClientConnectedAsync += _ => { Interlocked.Increment(ref connected); return Task.CompletedTask; };
        broker.InterceptingPublishAsync += _ => { Interlocked.Increment(ref publishes); return Task.CompletedTask; };
        await broker.StartAsync(port, listenLocalOnly: true, username: "u1", password: "p1");

        MqttFactory factory = new();
        // 错误密码的连接必须被拒且原因为 BadUserNameOrPassword；服务端拒绝时主动断链
        // 会让客户端侧改抛异常，此时记录异常文本便于与环境性问题区分
        IMqttClient bad = factory.CreateMqttClient();
        bool rejected;
        string rejectDetail;
        try
        {
            MqttClientConnectResult r = await bad.ConnectAsync(new MqttClientOptionsBuilder()
                .WithTcpServer("127.0.0.1", port).WithClientId("bad").WithCredentials("u1", "wrong").Build());
            rejected = r.ResultCode == MqttClientConnectResultCode.BadUserNameOrPassword;
            rejectDetail = $"ResultCode={r.ResultCode}";
        }
        catch (Exception ex)
        {
            rejected = true;
            rejectDetail = $"异常：{ex.Message}";
        }
        Assert.True(rejected, $"错误凭据的连接未被按 BadUserNameOrPassword 拒绝（{rejectDetail}）");
        bad.Dispose();

        // 正确凭据放行，且接入/转发事件触发
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        IMqttClient sub = factory.CreateMqttClient();
        sub.ApplicationMessageReceivedAsync += e =>
        {
            received.TrySetResult(Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment));
            return Task.CompletedTask;
        };
        await sub.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port).WithClientId("sub").WithCredentials("u1", "p1").WithCleanSession().Build());
        await sub.SubscribeAsync("cred/t");
        IMqttClient pub = factory.CreateMqttClient();
        await pub.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port).WithClientId("pub").WithCredentials("u1", "p1").WithCleanSession().Build());
        await pub.PublishAsync(new MqttApplicationMessageBuilder().WithTopic("cred/t").WithPayload("ok").Build());

        Assert.Equal("ok", await WithTimeout(received.Task));
        Assert.Equal(2, Volatile.Read(ref connected)); // 仅两个合法客户端计入
        Assert.Equal(1, Volatile.Read(ref publishes));

        sub.Dispose();
        pub.Dispose();
        await broker.StopAsync();
    }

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
        Assert.True(finished == task, "等待 broker 转发消息超时");
        return await task;
    }
}
