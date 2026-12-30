using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Enip;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// EtherNet/IP 通道视图模型（<see cref="ICommChannelViewModel"/> 实现）：监听端口配置
/// （配置页卡片数据源）与随主"启动/停止"联动的 44818 服务端生命周期。
/// 上位机以 EtherNet/IP 显式消息接入：TCP 符号寻址读写（面板端口名 + 0 基下标，未自定义即 X/Y/IR/HR），UDP ListIdentity 广播发现。
/// 连接参数仅在启动时一次性读取，运行中改值不生效（由主 VM 的 CanEditConnectionSettings 置灰）。
/// </summary>
public partial class EnipViewModel : ObservableObject, ICommChannelViewModel
{
    private readonly PlcDataStore _store;
    private readonly IStatusReporter _reporter;
    private readonly IPanelSnapshotProvider _panel;
    private EnipChannel? _channel;

    /// <summary>注入数据区、状态上报与面板点位快照来源（符号寻址范围随启动时的面板配置）。</summary>
    public EnipViewModel(PlcDataStore store, IStatusReporter reporter, IPanelSnapshotProvider panel)
    {
        _store = store;
        _reporter = reporter;
        _panel = panel;
    }

    /// <inheritdoc/>
    public string DisplayName => "EtherNet-IP";

    /// <summary>是否启用 EtherNet/IP 服务（配置页勾选；启用后随"启动/停止"同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>TCP/UDP 监听端口文本（配置页输入，启动前校验）。</summary>
    [ObservableProperty]
    private string _portText = "44818";

    /// <summary>是否仅监听本机（取消后监听 0.0.0.0，局域网可接入并响应广播发现）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <inheritdoc/>
    [ObservableProperty]
    private bool _isRunning;

    /// <inheritdoc/>
    public string StatusLabel => _channel is null
        ? ""
        : $":{_channel.Port} · 客户端 {_channel.ClientCount}"
          + (_channel.ErrorCount > 0 ? $" · 错误 {_channel.ErrorCount}" : "");

    /// <inheritdoc/>
    public async Task<string?> TryStartAsync()
    {
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
        {
            return "EtherNet-IP 启动失败：端口无效（1~65535）";
        }
        PortText = port.ToString();

        SettingsStore.PanelConfig panel = _panel.CaptureConfig();
        var channel = new EnipChannel(_store, new EnipChannelOptions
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
            return $"EtherNet-IP 启动失败：{ex.Message}";
        }
        _channel = channel;
        IsRunning = true;
        return null;
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        EnipChannel? channel = _channel;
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
            _reporter.Report($"EtherNet-IP 停止异常：{ex.Message}");
        }
    }
}
