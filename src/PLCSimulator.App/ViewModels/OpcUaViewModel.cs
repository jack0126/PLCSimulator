using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.OpcUa;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// OPC UA 通道视图模型（<see cref="ICommChannelViewModel"/> 实现）：监听端口配置
/// （配置页卡片数据源）与随主"启动/停止"联动的 opc.tcp 服务器生命周期。
/// 上位机以 OPC UA 客户端接入 opc.tcp://{host}:{port}，匿名 + SecurityPolicy None。
/// 连接参数仅在启动时一次性读取，运行中改值不生效（由主 VM 的 CanEditConnectionSettings 置灰）。
/// </summary>
public partial class OpcUaViewModel : CommChannelViewModelBase
{
    private readonly PlcDataStore _store;
    private readonly IPanelSnapshotProvider _panel;
    private OpcUaChannel? _channel;

    /// <summary>注入数据区、状态上报与面板点位快照来源（地址空间范围随启动时的面板配置）。</summary>
    public OpcUaViewModel(PlcDataStore store, IStatusReporter reporter, IPanelSnapshotProvider panel)
        : base(reporter)
    {
        _store = store;
        _panel = panel;
    }

    /// <inheritdoc/>
    public override string DisplayName => "OPC-UA";

    /// <summary>opc.tcp 监听端口文本（配置页输入，启动前校验）。</summary>
    [ObservableProperty]
    private string _portText = "4840";

    /// <summary>是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <inheritdoc/>
    public override string StatusLabel => _channel is null
        ? ""
        : $":{_channel.Port} · 会话 {_channel.SessionCount}"
          + (_channel.WriteErrorCount > 0 ? $" · 写入拒绝 {_channel.WriteErrorCount}" : "");

    /// <inheritdoc/>
    public override async Task<string?> TryStartAsync()
    {
        if (!TryParsePort(PortText, out int port))
        {
            return "OPC-UA 启动失败：端口无效（1~65535）";
        }
        PortText = port.ToString();

        var channel = new OpcUaChannel(_store, new OpcUaChannelOptions
        {
            Port = port,
            ListenLocalOnly = ListenLocalOnly,
            Areas = CapturePanelAreas(_panel),
        });
        try
        {
            await channel.StartAsync();
        }
        catch (Exception ex)
        {
            return $"OPC-UA 启动失败：{ex.Message}";
        }
        _channel = channel;
        IsRunning = true;
        return null;
    }

    /// <inheritdoc/>
    public override Task StopAsync() => StopServiceAsync(ref _channel, "OPC-UA", static c => c.StopAsync());
}
