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
public partial class ModbusTcpViewModel : ObservableObject, ICommChannelViewModel
{
    private readonly PlcDataStore _store;
    private readonly TrafficLog _trafficLog;
    private readonly IStatusReporter _reporter;
    private TcpServer? _server;

    /// <summary>注入数据区、通讯日志与状态上报（服务启停编排由主 VM 负责）。</summary>
    public ModbusTcpViewModel(PlcDataStore store, TrafficLog trafficLog, IStatusReporter reporter)
    {
        _store = store;
        _trafficLog = trafficLog;
        _reporter = reporter;
    }

    /// <inheritdoc/>
    public string DisplayName => "Modbus-TCP";

    /// <summary>是否启用 Modbus TCP 服务（配置页勾选；启用后随"启动/停止"同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled = true;

    /// <summary>TCP 监听端口文本（配置页输入，启动前经规范化校验）。</summary>
    [ObservableProperty]
    private string _portText = "502";

    /// <summary>TCP 是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <summary>TCP 服务是否运行中。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>运行中服务的参数摘要（如 ":502 · 客户端 2"），主状态栏轮询读取。</summary>
    public string StatusLabel => _server is null ? "" : $":{_server.Port} · 客户端 {_server.ClientCount}";

    /// <inheritdoc/>
    public async Task<string?> TryStartAsync()
    {
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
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
    public async Task StopAsync()
    {
        TcpServer? server = _server;
        if (server is null)
        {
            return;
        }
        _server = null;
        IsRunning = false;
        try
        {
            await server.StopAsync();
        }
        catch (Exception ex)
        {
            _reporter.Report($"TCP 停止异常：{ex.Message}");
        }
    }

    /// <summary>端口文本规范化：Trim 并剥前导 + 号后为有效端口则采用，否则回退默认 502。</summary>
    public static string NormalizePortText(string? raw)
    {
        string trimmed = (raw ?? "").Trim().TrimStart('+');
        return int.TryParse(trimmed, out int port) && port is >= 1 and <= 65535 ? trimmed : "502";
    }
}
