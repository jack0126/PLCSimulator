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
public partial class OpcUaViewModel : ObservableObject, ICommChannelViewModel
{
    private readonly PlcDataStore _store;
    private readonly IStatusReporter _reporter;
    private readonly IPanelSnapshotProvider _panel;
    private OpcUaChannel? _channel;

    /// <summary>注入数据区、状态上报与面板点位快照来源（地址空间范围随启动时的面板配置）。</summary>
    public OpcUaViewModel(PlcDataStore store, IStatusReporter reporter, IPanelSnapshotProvider panel)
    {
        _store = store;
        _reporter = reporter;
        _panel = panel;
    }

    /// <inheritdoc/>
    public string DisplayName => "OPC-UA";

    /// <summary>是否启用 OPC UA 服务（配置页勾选；启用后随"启动/停止"同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>opc.tcp 监听端口文本（配置页输入，启动前校验）。</summary>
    [ObservableProperty]
    private string _portText = "4840";

    /// <summary>是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <inheritdoc/>
    [ObservableProperty]
    private bool _isRunning;

    /// <inheritdoc/>
    public string StatusLabel => _channel is null
        ? ""
        : $":{_channel.Port} · 会话 {_channel.SessionCount}"
          + (_channel.WriteErrorCount > 0 ? $" · 写入拒绝 {_channel.WriteErrorCount}" : "");

    /// <inheritdoc/>
    public async Task<string?> TryStartAsync()
    {
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
        {
            return "OPC-UA 启动失败：端口无效（1~65535）";
        }
        PortText = port.ToString();

        SettingsStore.PanelConfig panel = _panel.CaptureConfig();
        var channel = new OpcUaChannel(_store, new OpcUaChannelOptions
        {
            Port = port,
            ListenLocalOnly = ListenLocalOnly,
            Areas = new Core.Communication.CommPointAreas(panel.InputCount, panel.OutputCount, panel.IrCount, panel.HrCount)
            {
                InputName = Notation.Input,
                OutputName = Notation.Output,
                IrName = Notation.InputRegister,
                HrName = Notation.HoldingRegister,
            },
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
    public async Task StopAsync()
    {
        OpcUaChannel? channel = _channel;
        if (channel is null)
        {
            return;
        }
        _channel = null;
        IsRunning = false;
        try
        {
            await channel.StopAsync();
        }
        catch (Exception ex)
        {
            _reporter.Report($"OPC-UA 停止异常：{ex.Message}");
        }
    }
}
