namespace PLCSimulator.Core.Communication;

/// <summary>
/// 通讯通道抽象：一种对外通讯方式（Modbus TCP/RTU，以及未来的 MQTT、OPC UA、EtherNet/IP 等）
/// 的生命周期契约。各协议服务实现本接口后，宿主即可按统一方式编排启动/停止，无需感知协议细节；
/// 数据交换一律通过 <see cref="Data.PlcDataStore"/> 完成，通道本身不持有 PLC 状态。
/// </summary>
public interface ICommChannel
{
    /// <summary>通道是否运行中。</summary>
    bool IsRunning { get; }

    /// <summary>启动通道服务；已在运行时抛 <see cref="InvalidOperationException"/>。ct 供外部联动停止。</summary>
    Task StartAsync(CancellationToken ct = default);

    /// <summary>停止通道服务并释放资源；未运行时为空操作。</summary>
    Task StopAsync();
}
