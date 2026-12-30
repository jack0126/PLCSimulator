using System.Collections.ObjectModel;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Logging;
using PLCSimulator.Core.Modbus;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// Modbus RTU 串口服务视图模型（<see cref="ICommChannelViewModel"/> 实现）：
/// 串口列表与参数配置（配置页数据源）、随主"启动/停止"联动的串口服务生命周期。
/// 连接参数仅在启动时一次性读取，运行中改值不生效（由主 VM 的 CanEditConnectionSettings 置灰）。
/// </summary>
public partial class RtuViewModel : ObservableObject, ICommChannelViewModel
{
    private readonly PlcDataStore _store;
    private readonly TrafficLog _trafficLog;
    private readonly IStatusReporter _reporter;
    private RtuServer? _server;

    /// <summary>注入数据区、通讯日志与状态上报（服务启停编排由主 VM 负责）。</summary>
    public RtuViewModel(PlcDataStore store, TrafficLog trafficLog, IStatusReporter reporter)
    {
        _store = store;
        _trafficLog = trafficLog;
        _reporter = reporter;
    }

    /// <summary>系统串口候选列表（<see cref="RefreshPorts"/> 重新枚举）。</summary>
    public ObservableCollection<string> ComPorts { get; } = new();

    /// <summary>波特率候选。</summary>
    public int[] BaudRates { get; } = [9600, 19200, 38400, 57600, 115200];

    /// <summary>数据位候选。</summary>
    public int[] DataBitsOptions { get; } = [5, 6, 7, 8];

    /// <summary>校验位候选（与 <see cref="System.IO.Ports.Parity"/> 名一致）。</summary>
    public string[] ParityOptions { get; } = ["None", "Odd", "Even", "Mark", "Space"];

    /// <summary>停止位候选。</summary>
    public string[] StopBitsOptions { get; } = ["1", "1.5", "2"];

    /// <summary>当前选用的串口；null 表示无可用/未选。</summary>
    [ObservableProperty]
    private string? _selectedComPort;

    /// <summary>当前选用的波特率。</summary>
    [ObservableProperty]
    private int _selectedBaudRate = 9600;

    /// <summary>当前选用的数据位。</summary>
    [ObservableProperty]
    private int _selectedDataBits = 8;

    /// <summary>当前选用的校验位。</summary>
    [ObservableProperty]
    private string _selectedParity = "None";

    /// <summary>当前选用的停止位。</summary>
    [ObservableProperty]
    private string _selectedStopBits = "1";

    /// <inheritdoc/>
    public string DisplayName => "Modbus-RTU";

    /// <summary>是否启用 RTU 串口服务（由主 VM 通讯方式五选一下拉同步；启用后随“启动/停止”同步开关）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>RTU 串口服务是否运行中。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>运行中 RTU 的串口参数摘要（如 COM3@9600-8-N-1），启动时快照，供主状态栏展示。</summary>
    public string StatusLabel { get; private set; } = "";

    /// <summary>CRC 错误计数（主状态栏报文统计展示）。</summary>
    public int CrcErrorCount => _server?.CrcErrorCount ?? 0;

    /// <summary>重新枚举系统串口（构造期与配置页“刷新”按钮调用）。</summary>
    [RelayCommand]
    public void RefreshPorts()
    {
        string? selected = SelectedComPort;
        ComPorts.Clear();
        foreach (string name in SerialPort.GetPortNames().OrderBy(n => n))
        {
            ComPorts.Add(name);
        }
        SelectedComPort = selected is not null && ComPorts.Contains(selected) ? selected : ComPorts.FirstOrDefault();
    }

    /// <inheritdoc/>
    public async Task<string?> TryStartAsync()
    {
        if (string.IsNullOrEmpty(SelectedComPort))
        {
            return "RTU 启动失败：请先选择串口";
        }
        var server = new RtuServer(_store, new RtuServerOptions
        {
            PortName = SelectedComPort,
            BaudRate = SelectedBaudRate,
            DataBits = SelectedDataBits,
            Parity = Enum.Parse<Parity>(SelectedParity),
            StopBits = SelectedStopBits switch
            {
                "1.5" => StopBits.OnePointFive,
                "2" => StopBits.Two,
                _ => StopBits.One,
            },
        }, _trafficLog);
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex)
        {
            return $"RTU 启动失败：{ex.Message}";
        }
        _server = server;
        StatusLabel = $"{server.PortName}@{server.BaudRate}-{SelectedDataBits}-{ParityAbbr(SelectedParity)}-{SelectedStopBits}";
        IsRunning = true;
        return null;
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        if (_server is null)
        {
            return;
        }
        RtuServer server = _server;
        _server = null;
        IsRunning = false;
        try
        {
            await server.StopAsync();
        }
        catch (Exception ex)
        {
            _reporter.Report($"RTU 停止异常：{ex.Message}");
        }
    }

    /// <summary>校验位缩写（8-N-1 记法）。</summary>
    private static string ParityAbbr(string parity) => parity switch
    {
        "Odd" => "O",
        "Even" => "E",
        "Mark" => "M",
        "Space" => "S",
        _ => "N",
    };
}
