namespace PLCSimulator.Core.Mqtt;

/// <summary>MQTT 通道参数。</summary>
public sealed class MqttChannelOptions
{
    /// <summary>broker 地址（IP 或主机名）。</summary>
    public string BrokerHost { get; init; } = "127.0.0.1";

    /// <summary>broker 端口，默认 1883。</summary>
    public int BrokerPort { get; init; } = 1883;

    /// <summary>MQTT 客户端标识。</summary>
    public string ClientId { get; init; } = "plcsim";

    /// <summary>topic 前缀（如 "plcsim"），无认证 broker 下按前缀隔离设备。</summary>
    public string TopicPrefix { get; init; } = "plcsim";

    /// <summary>遥测发布周期（ms），下限 50。</summary>
    public int PublishIntervalMs { get; init; } = 500;

    /// <summary>用户名；null/空表示匿名连接。</summary>
    public string? Username { get; init; }

    /// <summary>密码；仅在 <see cref="Username"/> 非空时使用。</summary>
    public string? Password { get; init; }

    /// <summary>首次连接超时（ms）；超时视为启动失败，运行中断线由自动重连处理。</summary>
    public int ConnectTimeoutMs { get; init; } = 5000;

    /// <summary>遥测发布的四区点位数量。</summary>
    public Communication.CommPointAreas Areas { get; init; }
}
