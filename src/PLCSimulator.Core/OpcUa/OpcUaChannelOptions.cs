using PLCSimulator.Core.Communication;

namespace PLCSimulator.Core.OpcUa;

/// <summary>OPC UA 通道参数。</summary>
public sealed class OpcUaChannelOptions
{
    /// <summary>opc.tcp 监听端口，默认 4840。</summary>
    public int Port { get; init; } = 4840;

    /// <summary>是否仅监听本机（true=127.0.0.1，false=0.0.0.0 局域网可接入）。</summary>
    public bool ListenLocalOnly { get; init; } = true;

    /// <summary>地址空间暴露的四区点位数量（取自面板点位配置，启动时快照）。</summary>
    public CommPointAreas Areas { get; init; }

    /// <summary>PKI 根目录（证书/信任存储）；null 用 %AppData%\PLCSimulator\OpcUa。</summary>
    public string? PkiRootPath { get; init; }

    /// <summary>数据区到节点值的同步周期（ms），决定外部写入（Modbus/面板/梯形图）在订阅中的最大可见延迟。</summary>
    public int SyncIntervalMs { get; init; } = 100;
}
