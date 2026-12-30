using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;
using PLCSimulator.Core.Mqtt;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// MQTT 通道视图模型（<see cref="ICommChannelViewModel"/> 实现）：broker 连接参数配置
/// （配置页卡片数据源）与随主"启动/停止"联动的客户端生命周期。
/// 固定约定：周期发布面板点位遥测，订阅 Y/HR 写入指令（topic 与载荷格式见 Core 的 MqttPayload）。
/// 连接参数仅在启动时一次性读取，运行中改值不生效（由主 VM 的 CanEditConnectionSettings 置灰）。
/// </summary>
public partial class MqttViewModel : ObservableObject, ICommChannelViewModel
{
    private readonly PlcDataStore _store;
    private readonly TrafficLog _trafficLog;
    private readonly IStatusReporter _reporter;
    private readonly IPanelSnapshotProvider _panel;
    private MqttChannel? _channel;
    private EmbeddedMqttBroker? _broker;

    /// <summary>注入数据区、通讯日志、状态上报与面板点位快照来源（遥测数量随启动时的面板配置）。</summary>
    public MqttViewModel(PlcDataStore store, TrafficLog trafficLog, IStatusReporter reporter, IPanelSnapshotProvider panel)
    {
        _store = store;
        _trafficLog = trafficLog;
        _reporter = reporter;
        _panel = panel;
    }

    /// <inheritdoc/>
    public string DisplayName => "MQTT";

    /// <summary>是否启用 MQTT 通道（配置页勾选；启用后随"启动/停止"同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>broker 地址（IP 或主机名）。</summary>
    [ObservableProperty]
    private string _brokerHost = "127.0.0.1";

    /// <summary>broker 端口文本（配置页输入，启动前校验）。</summary>
    [ObservableProperty]
    private string _brokerPortText = "1883";

    /// <summary>MQTT 客户端标识。</summary>
    [ObservableProperty]
    private string _clientId = "plcsim";

    /// <summary>topic 前缀（telemetry 与 write/{区名} 均以此为根，区名取面板端口名小写快照）。</summary>
    [ObservableProperty]
    private string _topicPrefix = "plcsim";

    /// <summary>遥测发布周期文本（ms，50~60000）。</summary>
    [ObservableProperty]
    private string _publishIntervalText = "500";

    /// <summary>broker 用户名；留空表示匿名连接。</summary>
    [ObservableProperty]
    private string _username = "";

    /// <summary>broker 密码（明文存于 settings.json，随设置导出；仅用户名非空时使用）。</summary>
    [ObservableProperty]
    private string _password = "";

    /// <summary>是否启用内置 broker：勾选后启动时先拉起内嵌 MQTT 服务端，通道自动连 127.0.0.1:监听端口，免外部 broker。</summary>
    [ObservableProperty]
    private bool _builtInBrokerEnabled;

    /// <summary>内置 broker 监听端口文本（启动前校验 1~65535）。</summary>
    [ObservableProperty]
    private string _builtInBrokerPortText = "1883";

    /// <summary>内置 broker 是否仅监听本机（取消后监听 0.0.0.0，局域网客户端可接入，与 OPC-UA/EtherNet-IP 同约定）。</summary>
    [ObservableProperty]
    private bool _builtInBrokerListenLocalOnly = true;

    partial void OnBuiltInBrokerEnabledChanged(bool value) => OnPropertyChanged(nameof(CanEditExternalBroker));

    /// <summary>外部 Broker 地址/端口是否可编辑（勾选内置 broker 时禁用：连接目标固定为内置端点，原值保留不受影响）。</summary>
    public bool CanEditExternalBroker => !BuiltInBrokerEnabled;

    /// <inheritdoc/>
    [ObservableProperty]
    private bool _isRunning;

    /// <inheritdoc/>
    public string StatusLabel => _channel is null
        ? ""
        : $"{(_broker is null ? $"{BrokerHost}:{BrokerPortText}" : $"内置broker:{_broker.Port}")} · {(_channel.IsConnected ? "已连接" : "重连中")} · 已发 {_channel.PublishedCount}"
          + (_channel.WriteErrorCount > 0 ? $" · 写入错误 {_channel.WriteErrorCount}" : "");

    /// <inheritdoc/>
    public async Task<string?> TryStartAsync()
    {
        string connectHost;
        int connectPort;
        if (BuiltInBrokerEnabled)
        {
            if (!int.TryParse(BuiltInBrokerPortText.Trim(), out int bp) || bp is < 1 or > 65535)
            {
                return "MQTT 启动失败：内置 broker 监听端口无效（1~65535）";
            }
            BuiltInBrokerPortText = bp.ToString();
            string? user = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim();
            var broker = new EmbeddedMqttBroker();
            try
            {
                // 用户名非空时 broker 端同步校验接入凭据，局域网放开也不裸奔
                await broker.StartAsync(bp, BuiltInBrokerListenLocalOnly, user, string.IsNullOrEmpty(Password) ? null : Password);
            }
            catch (Exception ex)
            {
                broker.Dispose();
                return $"MQTT 启动失败：内置 broker 无法监听端口 {bp}（{ex.Message}）";
            }
            _broker = broker;
            // 通道只连内置 broker；不覆写外部地址/端口配置，取消勾选后原值仍在
            connectHost = "127.0.0.1";
            connectPort = bp;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(BrokerHost))
            {
                return "MQTT 启动失败：broker 地址不能为空";
            }
            if (!int.TryParse(BrokerPortText.Trim(), out int port) || port is < 1 or > 65535)
            {
                return "MQTT 启动失败：broker 端口无效（1~65535）";
            }
            BrokerPortText = port.ToString();
            connectHost = BrokerHost.Trim();
            connectPort = port;
        }
        if (string.IsNullOrWhiteSpace(ClientId))
        {
            await StopBrokerAsync();
            return "MQTT 启动失败：客户端 ID 不能为空";
        }
        string prefix = TopicPrefix.Trim();
        if (!MqttTopics.IsValidPrefix(prefix))
        {
            await StopBrokerAsync();
            return "MQTT 启动失败：topic 前缀不能为空、含空白或通配符 +/#，且不以 / 开头结尾";
        }
        if (!int.TryParse(PublishIntervalText.Trim(), out int intervalMs) || intervalMs is < 50 or > 60000)
        {
            await StopBrokerAsync();
            return "MQTT 启动失败：发布间隔无效（50~60000 ms）";
        }
        PublishIntervalText = intervalMs.ToString();
        TopicPrefix = prefix;

        SettingsStore.PanelConfig panel = _panel.CaptureConfig();
        var channel = new MqttChannel(_store, new MqttChannelOptions
        {
            BrokerHost = connectHost,
            BrokerPort = connectPort,
            ClientId = ClientId.Trim(),
            TopicPrefix = prefix,
            PublishIntervalMs = intervalMs,
            Username = string.IsNullOrWhiteSpace(Username) ? null : Username.Trim(),
            Password = Password,
            Areas = new Core.Communication.CommPointAreas(panel.InputCount, panel.OutputCount, panel.IrCount, panel.HrCount)
            {
                InputName = Notation.Input,
                OutputName = Notation.Output,
                IrName = Notation.InputRegister,
                HrName = Notation.HoldingRegister,
            },
        }, _trafficLog);
        try
        {
            await channel.StartAsync();
        }
        catch (Exception ex)
        {
            await StopBrokerAsync(); // 通道启动失败时内置 broker 一并回收，不留孤儿监听
            return $"MQTT 启动失败：{ex.Message}";
        }
        _channel = channel;
        IsRunning = true;
        return null;
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        MqttChannel? channel = _channel;
        if (channel is not null)
        {
            _channel = null;
            IsRunning = false;
            try
            {
                await channel.StopAsync();
            }
            catch (Exception ex)
            {
                _reporter.Report($"MQTT 停止异常：{ex.Message}");
            }
        }
        await StopBrokerAsync();
    }

    private async Task StopBrokerAsync()
    {
        EmbeddedMqttBroker? broker = _broker;
        if (broker is null)
        {
            return;
        }
        _broker = null;
        try
        {
            await broker.StopAsync();
        }
        catch (Exception ex)
        {
            _reporter.Report($"内置 broker 停止异常：{ex.Message}");
        }
    }
}
