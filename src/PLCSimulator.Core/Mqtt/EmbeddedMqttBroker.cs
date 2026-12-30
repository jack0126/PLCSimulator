using System.Net;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace PLCSimulator.Core.Mqtt;

/// <summary>
/// 内置 MQTT broker（可选组件，仅转发消息、不触碰数据区）：主程序内嵌 MQTTnet 服务端，
/// 免去外部 broker——MQTT 通道直接连 127.0.0.1:监听端口即可自测；
/// <paramref name="listenLocalOnly"/> 取消时监听 0.0.0.0，局域网上位机也可接入同一 broker。
/// 传入 username 时 broker 端同步校验接入凭据（密码需与之一致），匿名/错密码连接被拒绝。
/// 端口被占用等启动失败抛异常，由调用方转成提示文本。
/// </summary>
public sealed class EmbeddedMqttBroker : IDisposable
{
    private readonly MqttFactory _factory = new();
    private MqttServer? _server;

    /// <summary>是否已启动（含运行中，不含已停止）。</summary>
    public bool IsRunning => _server is not null;

    /// <summary>当前监听端口（未启动时为 0）。</summary>
    public int Port { get; private set; }

    /// <summary>接入/断开/转发事件钩子（演示工具打报文日志用，需在 StartAsync 前订阅）。</summary>
    public event Func<ClientConnectedEventArgs, Task>? ClientConnectedAsync;

    /// <summary>客户端断开事件钩子。</summary>
    public event Func<ClientDisconnectedEventArgs, Task>? ClientDisconnectedAsync;

    /// <summary>发布转发拦截事件钩子（仅观察，不改写）。</summary>
    public event Func<InterceptingPublishEventArgs, Task>? InterceptingPublishAsync;

    /// <summary>启动 broker 监听指定端口；listenLocalOnly 时仅绑定 127.0.0.1；username 非空时校验接入凭据。</summary>
    public async Task StartAsync(int port, bool listenLocalOnly, string? username = null, string? password = null, CancellationToken ct = default)
    {
        if (_server is not null)
        {
            throw new InvalidOperationException("内置 broker 已在运行");
        }
        MqttServerOptionsBuilder builder = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(port);
        if (listenLocalOnly)
        {
            builder = builder.WithDefaultEndpointBoundIPAddress(IPAddress.Loopback);
        }
        MqttServer server = _factory.CreateMqttServer(builder.Build());
        if (!string.IsNullOrEmpty(username))
        {
            string expectPwd = password ?? "";
            server.ValidatingConnectionAsync += e =>
            {
                if (e.UserName != username || (e.Password ?? "") != expectPwd)
                {
                    e.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                }
                return Task.CompletedTask;
            };
        }
        server.ClientConnectedAsync += e => ClientConnectedAsync?.Invoke(e) ?? Task.CompletedTask;
        server.ClientDisconnectedAsync += e => ClientDisconnectedAsync?.Invoke(e) ?? Task.CompletedTask;
        server.InterceptingPublishAsync += e => InterceptingPublishAsync?.Invoke(e) ?? Task.CompletedTask;
        try
        {
            await server.StartAsync();
        }
        catch (Exception)
        {
            server.Dispose();
            throw;
        }
        _server = server;
        Port = port;
    }

    /// <summary>停止 broker（幂等，未启动时直接返回）。</summary>
    public async Task StopAsync()
    {
        MqttServer? server = _server;
        if (server is null)
        {
            return;
        }
        _server = null;
        Port = 0;
        try
        {
            await server.StopAsync();
        }
        catch (Exception)
        {
            // 停止异常不影响释放
        }
        server.Dispose();
    }

    /// <summary>同步停止（应用退出兜底路径用）。</summary>
    public void Dispose() => StopAsync().GetAwaiter().GetResult();
}
