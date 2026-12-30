using PLCSimulator.Core.Communication;

namespace PLCSimulator.Core.Enip;

/// <summary>EtherNet/IP 通道参数。</summary>
public sealed class EnipChannelOptions
{
    /// <summary>TCP/UDP 监听端口，标准端口 44818（被占用可改高位端口）。</summary>
    public int Port { get; init; } = 44818;

    /// <summary>是否仅监听本机（true=127.0.0.1，false=0.0.0.0 局域网可接入）。</summary>
    public bool ListenLocalOnly { get; init; } = true;

    /// <summary>符号寻址允许的四区点位数量（取自面板点位配置，启动时快照）。</summary>
    public CommPointAreas Areas { get; init; }

    /// <summary>最大并发客户端数。</summary>
    public int MaxClients { get; init; } = 8;

    /// <summary>客户端空闲超时秒数（超时断开连接，0=不限），与 Modbus TCP 同约定。</summary>
    public int IdleTimeoutSeconds { get; init; } = 60;

    /// <summary>Identity 对象厂商 ID（自定值，供上位机浏览时识别）。</summary>
    public ushort VendorId { get; init; } = 0x01D7;

    /// <summary>Identity 对象产品名称（ListIdentity 应答与 TCP 身份读取返回）。</summary>
    public string ProductName { get; init; } = "PLCSimulator";
}
