using System.ComponentModel;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 通讯通道视图模型契约：主 VM 启停编排、状态栏汇总与配置页卡片依赖的统一接口。
/// 每种通讯方式（Modbus TCP/RTU，以及未来的 MQTT、OPC UA、EtherNet/IP 等）各有一个实现 VM，
/// 自持配置属性、服务生命周期与状态摘要；新增通讯方式只需实现本接口、在 Settings 加配置节、
/// 配置页加卡片并加入主 VM 的 Channels 列表，编排逻辑无需改动。
/// </summary>
public interface ICommChannelViewModel : INotifyPropertyChanged
{
    /// <summary>通道显示名（如 "Modbus-TCP"），用于状态栏与提示文案。</summary>
    string DisplayName { get; }

    /// <summary>是否启用该通道（配置页勾选；启用后随主"启动/停止"同步开关）。</summary>
    bool Enabled { get; }

    /// <summary>通道服务是否运行中（变化须经 PropertyChanged 通知主 VM 刷新运行态）。</summary>
    bool IsRunning { get; }

    /// <summary>运行参数摘要（如 ":502 · 客户端 2"），与 <see cref="DisplayName"/> 拼接进状态栏。</summary>
    string StatusLabel { get; }

    /// <summary>按当前配置启动服务；成功返回 null，失败返回错误描述文本（不抛异常）。</summary>
    Task<string?> TryStartAsync();

    /// <summary>停止服务；未运行时为空操作，停止异常经状态上报而非抛出。</summary>
    Task StopAsync();
}
