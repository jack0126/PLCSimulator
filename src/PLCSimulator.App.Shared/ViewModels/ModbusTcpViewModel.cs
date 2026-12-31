using System.IO;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;
using PLCSimulator.Core.Modbus;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// Modbus TCP 服务视图模型：监听参数配置（配置页卡片数据源）与随主"启动/停止"联动的服务生命周期。
/// 连接参数仅在启动时一次性读取，运行中改值不生效（由主 VM 的 CanEditConnectionSettings 置灰）。
/// </summary>
public partial class ModbusTcpViewModel : CommChannelViewModelBase
{
    private readonly PlcDataStore _store;
    private readonly TrafficLog _trafficLog;
    private TcpServer? _server;

    /// <summary>注入数据区、通讯日志与状态上报（服务启停编排由主 VM 负责）。</summary>
    public ModbusTcpViewModel(PlcDataStore store, TrafficLog trafficLog, IStatusReporter reporter)
        : base(reporter)
    {
        _store = store;
        _trafficLog = trafficLog;
        // 首启默认启用 Modbus-TCP（原字段初值语义）：无 settings.json 时 LoadSettings 提前返回、
        // ApplyCommMode 不触发，若不在此置 true 则五通道全停用、无法启动
        Enabled = true;
    }

    /// <inheritdoc/>
    public override string DisplayName => "Modbus-TCP";

    /// <summary>TCP 监听端口文本（配置页输入，启动前经规范化校验）。</summary>
    [ObservableProperty]
    private string _portText = "502";

    /// <summary>TCP 是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <inheritdoc/>
    public override string StatusLabel => _server is null ? "" : $":{_server.Port} · 客户端 {_server.ClientCount}";

    /// <inheritdoc/>
    public override async Task<string?> TryStartAsync()
    {
        if (!TryParsePort(PortText, out int port))
        {
            return "TCP 端口无效（1~65535）";
        }

        var server = new TcpServer(_store, new TcpServerOptions
        {
            Port = port,
            Address = ListenLocalOnly ? IPAddress.Loopback : IPAddress.Any,
        }, _trafficLog);
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return $"TCP 启动失败：{ex.Message}";
        }

        _server = server;
        PortText = server.Port.ToString();
        IsRunning = true;
        return null;
    }

    /// <inheritdoc/>
    public override Task StopAsync() => StopServiceAsync(ref _server, "TCP", static s => s.StopAsync());
}
