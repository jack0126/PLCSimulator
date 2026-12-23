using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using PLCSimulator.Core.Logging;
using PLCSimulator.Core.Modbus;

namespace PLCSimulator.App.ViewModels;

/// <summary>主窗口视图模型：TCP/RTU/梯形图/MCP 的启停编排、连接设置持久化与子视图模型组合根。</summary>
public partial class MainWindowViewModel : ObservableObject, IStatusReporter, IAddressLockProvider
{
    private readonly PlcDataStore _store = new();
    private readonly TrafficLog _trafficLog = new();
    private readonly IDialogService _dialogs;
    private readonly Action _shutdownApplication;
    private TcpServer? _server;

    /// <summary>组合根：创建各子视图模型并接线联动，随后载入持久化设置、刷新串口列表并自动载入梯形图集合。
    /// shutdownApplication 由主窗口注入（关闭当前应用进程），保持 VM 层零 WPF 依赖。</summary>
    public MainWindowViewModel(IDialogService dialogs, Action shutdownApplication)
    {
        _dialogs = dialogs;
        _shutdownApplication = shutdownApplication;
        Panel = new PanelViewModel(_store, this, this, dialogs, SaveSettings);
        // 梯形图集合列表与扫描引擎由 LadderViewModel 创建（引擎直接扫描该列表）
        Ladder = new LadderViewModel(_store, this, dialogs, SaveSettings);
        LadderEngine = Ladder.Engine;
        // 底部日志区两张卡片各自的 VM；MCP 日志服务实例同时注入 MCP 服务 VM 供主机记录
        CommLog = new CommLogViewModel(_trafficLog);
        McpLog = new McpLogViewModel();
        // RTU 串口服务 VM：配置页串口参数数据源，启停由本 VM 编排
        Rtu = new RtuViewModel(_store, _trafficLog, this);
        // MCP 服务生命周期由 McpViewModel 管理，随主“启动/停止”联动
        Mcp = new McpViewModel(_store, Panel, LadderEngine, this, () => IsRunning, McpLog.Service);
        // 工具栏视图模型：启停委托回调本 VM 的编排逻辑，快照/设置导入导出/主题/设置入口自持
        Toolbar = new ToolbarViewModel(_store, LadderEngine, this,
            StartAsync, StopAsync, CanStart, CanStop, SaveSettings, dialogs, () => dialogs.ShowSettings(this), RestartApp, () => !IsAnyRunning,
            () => Ladder.HasUnsavedChanges);
        // 四区表格各有一个专属子类 VM（区域与标题在子类构造中固定），梯形图运行期间写入的地址视为锁定，手动编辑给出提示而非静默覆盖
        Coils = new CoilsViewModel(_store, this, this);
        DiscreteInputs = new DiscreteInputsViewModel(_store, this, this);
        InputRegisters = new InputRegistersViewModel(_store, this, this);
        HoldingRegisters = new HoldingRegistersViewModel(_store, this, this);
        Areas = [Coils, DiscreteInputs, InputRegisters, HoldingRegisters];
        // RTU 运行状态变化影响连接设置可编辑性与状态栏，统一在此回传通知
        Rtu.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RtuViewModel.IsRunning))
            {
                OnPropertyChanged(nameof(IsAnyRunning));
                OnPropertyChanged(nameof(CanEditConnectionSettings));
                Toolbar.RefreshConnectionCommands();
            }
        };
        LoadSettings();
        Rtu.RefreshPorts();
        // 梯形图集合从 Ladders 目录自动载入（无文件时建默认"主程序"）
        Ladder.LoadFromDisk();
    }

    /// <summary>子 VM 的状态提示统一回写到状态栏提示文本。</summary>
    void IStatusReporter.Report(string message) => HintText = message;

    /// <summary>梯形图运行期间被梯级驱动的地址视为锁定，面板与四区表格手动编辑给出提示。</summary>
    bool IAddressLockProvider.IsLocked(DataArea area, int index) => LadderEngine.IsLocked(area, index);

    /// <summary>面板视图模型（主界面 X/Y/IR/HR 面板数据源，同时作为 MCP 的面板快照提供方）。</summary>
    public PanelViewModel Panel { get; }

    /// <summary>梯形图扫描引擎（集合列表由 Ladder 视图模型维护）。</summary>
    public LadderEngine LadderEngine { get; }

    /// <summary>梯形图编辑器视图模型（梯形图页数据源，自持集合列表并供引擎扫描）。</summary>
    public LadderViewModel Ladder { get; }

    /// <summary>MCP 服务视图模型（MCP服务页与配置页 MCP 卡片的数据源）。</summary>
    public McpViewModel Mcp { get; }

    /// <summary>RTU 串口服务视图模型（配置页 RTU 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public RtuViewModel Rtu { get; }

    /// <summary>顶部工具栏视图模型（启停/快照/主题/设置按钮的数据源）。</summary>
    public ToolbarViewModel Toolbar { get; }

    /// <summary>通讯日志卡片视图模型（底部日志区「通讯日志」列表数据源）。</summary>
    public CommLogViewModel CommLog { get; }

    /// <summary>MCP 日志卡片视图模型（底部日志区「MCP日志」列表数据源）。</summary>
    public McpLogViewModel McpLog { get; }

    /// <summary>线圈（0x）区表格视图模型。</summary>
    public CoilsViewModel Coils { get; }
    /// <summary>离散输入（1x）区表格视图模型。</summary>
    public DiscreteInputsViewModel DiscreteInputs { get; }
    /// <summary>输入寄存器（3x）区表格视图模型。</summary>
    public InputRegistersViewModel InputRegisters { get; }
    /// <summary>保持寄存器（4x）区表格视图模型。</summary>
    public HoldingRegistersViewModel HoldingRegisters { get; }
    /// <summary>四区表格视图模型列表（页签顺序），由 200ms 定时器统一驱动刷新。</summary>
    public IReadOnlyList<RegisterAreaViewModel> Areas { get; }

    /// <summary>浮点字序候选列表（配置页下拉数据源）。</summary>
    public FloatWordOrder[] FloatWordOrders { get; } = Enum.GetValues<FloatWordOrder>();

    // ---------- 连接控制 ----------

    /// <summary>TCP 监听端口文本（配置页输入，启动前经规范化校验）。</summary>
    [ObservableProperty]
    private string _portText = "502";

    /// <summary>TCP 是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <summary>TCP 服务是否运行中（工具栏主“启动/停止”的目标状态）。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>状态栏运行状态文本（已停止 / 运行中等）。</summary>
    [ObservableProperty]
    private string _statusText = "已停止";

    /// <summary>状态栏统计文本（当前为 RTU CRC 错误计数，无异常时为空）。</summary>
    [ObservableProperty]
    private string _statText = "";

    /// <summary>操作提示（如地址锁定拒绝、启动失败原因）。</summary>
    [ObservableProperty]
    private string _hintText = "";

    /// <summary>任一服务（TCP 或 RTU）运行中，驱动状态胶囊圆点与底色。</summary>
    public bool IsAnyRunning => IsRunning || Rtu.IsRunning;

    /// <summary>服务停止后才允许修改连接类配置（TCP 端口/仅本机、RTU 启用与串口参数），这些值在启动时一次性读取，运行中改值不会生效。</summary>
    public bool CanEditConnectionSettings => !IsAnyRunning;

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsAnyRunning));
        OnPropertyChanged(nameof(CanEditConnectionSettings));
        Toolbar.RefreshConnectionCommands();
    }

    /// <summary>是否启用梯形图功能（配置页勾选；启用后扫描引擎随“启动/停止”同步开关）。</summary>
    [ObservableProperty]
    private bool _ladderEnabled = true;

    partial void OnLadderEnabledChanged(bool value)
    {
        if (!value)
        {
            _ = StopLadderScanAsync();
        }
        else if (IsRunning)
        {
            // 停止尚未完成时先记录待启动，避免快速开关后扫描停留在停止状态
            if (_ladderStopPending)
            {
                _ladderStartPending = true;
            }
            else
            {
                Ladder.StartWithServer();
            }
        }
    }

    private bool _ladderStopPending;
    private bool _ladderStartPending;

    private async Task StopLadderScanAsync()
    {
        _ladderStopPending = true;
        try
        {
            await Ladder.StopWithServerAsync();
        }
        catch (Exception ex)
        {
            HintText = $"梯形图扫描停止失败：{ex.Message}";
        }
        finally
        {
            _ladderStopPending = false;
            if (_ladderStartPending)
            {
                _ladderStartPending = false;
                if (LadderEnabled && IsRunning)
                {
                    Ladder.StartWithServer();
                }
            }
        }
    }

    /// <summary>底部日志区当前卡片：false=通讯日志（默认），true=MCP 日志。</summary>
    [ObservableProperty]
    private bool _showMcpLog;

    [RelayCommand]
    private void SwitchLogCard(string card) => ShowMcpLog = card == "mcp";

    /// <summary>底部日志区是否收起：true=只保留工具条行。</summary>
    [ObservableProperty]
    private bool _logCollapsed;

    [RelayCommand]
    private void ToggleLogCollapse()
    {
        LogCollapsed = !LogCollapsed;
        SaveSettings(); // 收起/展开状态随 settings.json 持久化，下次启动恢复
    }

    /// <summary>收起/展开按钮图标（Segoe MDL2：展开态向下、收起态向上）。</summary>
    public string LogCollapseGlyph => LogCollapsed ? "\uE70E" : "\uE70D";

    partial void OnLogCollapsedChanged(bool value) => OnPropertyChanged(nameof(LogCollapseGlyph));

    // ---------- 显示设置 ----------

    /// <summary>浮点显示字序（配置页选择，影响四区表格浮点列解读）。</summary>
    [ObservableProperty]
    private FloatWordOrder _floatWordOrder = FloatWordOrder.CDAB;

    /// <summary>地址显示是否按 1 基（PLC 惯例）；false 则显示 Modbus 0 基地址。</summary>
    [ObservableProperty]
    private bool _oneBasedAddress = true;

    /// <summary>UI 定时器（200ms）调用。</summary>
    public void Tick()
    {
        // 地址显示与表格内容始终刷新（未启动时也可手动编辑并看到回读）
        Panel.Refresh();
        Ladder.Refresh();
        foreach (var area in Areas)
        {
            area.Refresh(FloatWordOrder, OneBasedAddress);
        }

        if (_server is not null || Rtu.IsRunning)
        {
            StatusText = BuildStatus();
            StatText = Rtu.CrcErrorCount > 0
                ? $"RX {_trafficLog.RxCount} · TX {_trafficLog.TxCount} · CRC错误 {Rtu.CrcErrorCount}"
                : $"RX {_trafficLog.RxCount} · TX {_trafficLog.TxCount}";
            CommLog.Refresh();
        }
    }

    private string BuildStatus()
    {
        var parts = new List<string>();
        if (_server is not null)
        {
            parts.Add($"TCP :{_server.Port} · 客户端 {_server.ClientCount}");
        }
        if (Rtu.IsRunning)
        {
            parts.Add($"RTU {Rtu.StatusLabel}");
        }
        return parts.Count == 0 ? "已停止" : "运行中 · " + string.Join("  |  ", parts);
    }

    private async Task StartAsync()
    {
        // 启用梯形图时先做连通性预检：存在连不通的路线即取消整个启动（TCP/RTU/MCP 均不启动）并列出原因；
        // 预检是启动路径的唯一校验入口，下方 StartWithServer 按 connectivityPrechecked 跳过引擎内重复校验
        if (LadderEnabled && Ladder.PrecheckConnectivity())
        {
            return;
        }
        if (!int.TryParse(PortText.Trim(), out int port) || port is < 1 or > 65535)
        {
            HintText = "TCP 端口无效（1~65535）";
            return;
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
            HintText = $"TCP 启动失败：{ex.Message}";
            return;
        }

        // 启用 RTU 时同步启动；RTU 失败仅提示，不阻断 TCP（可稍后修正串口配置再重启）
        if (Rtu.Enabled)
        {
            string? rtuError = Rtu.TryStart();
            if (rtuError is not null)
            {
                HintText = rtuError;
            }
        }

        _server = server;
        PortText = server.Port.ToString();
        CommLog.Reset();
        IsRunning = true;
        StatusText = BuildStatus();

        // 启用梯形图时同步启动扫描引擎（无梯级时静默跳过）；连通性已由启动入口预检，跳过引擎内重复校验
        if (LadderEnabled)
        {
            Ladder.StartWithServer(connectivityPrechecked: true);
        }

        // 启用 MCP 服务时同步启动；失败仅提示，不阻断 TCP（与 RTU 同语义）
        if (Mcp.Enabled)
        {
            await Mcp.StartWithServerAsync();
        }
    }

    private bool CanStart() => !IsRunning;

    private bool CanStop() => IsRunning;

    private async Task StopAsync()
    {
        await Ladder.StopWithServerAsync();
        // 无条件停止：即便此刻 host 内部已短暂为空（排队重启占用 gate），也要置目标状态为停止，阻止后续重启复活
        await Mcp.StopWithServerAsync();
        Rtu.Stop();
        TcpServer? server = _server;
        if (server is not null)
        {
            await server.StopAsync();
            _server = null;
        }
        IsRunning = false;
        StatusText = BuildStatus();
        StatText = "";
    }

    // ---------- 关窗清理与设置持久化 ----------

    /// <summary>关窗清理：同步停止 RTU、TCP 与 MCP 服务，避免进程存活期间串口/端口残留占用。</summary>
    public void ShutdownServices()
    {
        Rtu.Stop();
        Mcp.Shutdown();
        try
        {
            Task.Run(() => LadderEngine.StopAsync()).GetAwaiter().GetResult();
        }
        catch
        {
            // 关窗清理失败忽略，进程退出由系统回收
        }
        TcpServer? server = _server;
        _server = null;
        if (server is not null)
        {
            try
            {
                // 切到线程池等待，避免 UI 同步上下文下 StopAsync 续延死锁
                Task.Run(() => server.StopAsync()).GetAwaiter().GetResult();
            }
            catch
            {
                // 关窗清理失败忽略，进程退出由系统回收
            }
        }
    }

    private void LoadSettings()
    {
        SettingsStore.Settings? s = SettingsStore.Load();
        // 面板配置优先取 settings.json 的 Panel 节；缺失时一次性迁移旧版 panel.json
        Panel.ApplyConfig(s?.Panel ?? PanelViewModel.LoadLegacyFileConfig());
        if (s is null)
        {
            return;
        }
        // 旧版可保存 " 502"/"+502" 一类脏串，而输入框过滤会在打开设置时把非法初值静默回退清空——载入时先规范化，重置发生时给出提示
        string normalizedPort = NormalizePortText(s.PortText);
        if (normalizedPort != s.PortText)
        {
            HintText = $"端口配置无效（\"{s.PortText}\"），已重置为 {normalizedPort}";
        }
        PortText = normalizedPort;
        ListenLocalOnly = s.ListenLocalOnly;
        Rtu.Enabled = s.RtuEnabled;
        LadderEnabled = s.LadderEnabled;
        Mcp.ApplySavedSettings(s.McpEnabled, s.McpListenLocalOnly);
        LogCollapsed = s.LogCollapsed;
        Ladder.LastXmlDir = s.LadderDialogDir;
        Rtu.SelectedComPort = s.SelectedComPort; // 可用性由随后的 RefreshPorts 校验回退
        if (Rtu.BaudRates.Contains(s.SelectedBaudRate))
        {
            Rtu.SelectedBaudRate = s.SelectedBaudRate;
        }
        if (Rtu.DataBitsOptions.Contains(s.SelectedDataBits))
        {
            Rtu.SelectedDataBits = s.SelectedDataBits;
        }
        if (Rtu.ParityOptions.Contains(s.SelectedParity))
        {
            Rtu.SelectedParity = s.SelectedParity;
        }
        if (Rtu.StopBitsOptions.Contains(s.SelectedStopBits))
        {
            Rtu.SelectedStopBits = s.SelectedStopBits;
        }
    }

    /// <summary>端口文本规范化：Trim 并剥前导 + 号后为有效端口则采用，否则回退默认 502。</summary>
    private static string NormalizePortText(string? raw)
    {
        string trimmed = (raw ?? "").Trim().TrimStart('+');
        return int.TryParse(trimmed, out int port) && port is >= 1 and <= 65535 ? trimmed : "502";
    }

    /// <summary>将当前全部连接/显示/面板设置写回 settings.json（关窗、启停与相关变更后调用；写盘失败静默忽略）。</summary>
    public void SaveSettings()
    {
        // 设置导入后本会话不再回写内存值，避免关窗/改主题等操作覆盖刚导入的配置（重启后读取导入内容）
        if (SettingsImported)
        {
            return;
        }
        SettingsStore.Save(new SettingsStore.Settings
        {
            Theme = ThemeManager.Current,
            PortText = PortText,
            ListenLocalOnly = ListenLocalOnly,
            RtuEnabled = Rtu.Enabled,
            LadderEnabled = LadderEnabled,
            McpEnabled = Mcp.Enabled,
            McpListenLocalOnly = Mcp.ListenLocalOnly,
            LogCollapsed = LogCollapsed,
            LadderDialogDir = Ladder.LastXmlDir,
            SelectedComPort = Rtu.SelectedComPort,
            SelectedBaudRate = Rtu.SelectedBaudRate,
            SelectedDataBits = Rtu.SelectedDataBits,
            SelectedParity = Rtu.SelectedParity,
            SelectedStopBits = Rtu.SelectedStopBits,
            Panel = Panel.CaptureConfig(),
        });
    }

    // ---------- 设置导入导出 ----------

    /// <summary>设置导入成功后置位：本会话跳过 SaveSettings 的内存值回写（重启后由新进程读取导入的配置）。</summary>
    public bool SettingsImported { get; private set; }

    /// <summary>重启应用：启动自身新进程，成功后才关闭当前应用（设置导入完成后由工具栏调用；启动失败时当前实例继续可用）。</summary>
    private void RestartApp()
    {
        SettingsImported = true;
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null && Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }) is not null)
            {
                _shutdownApplication();
            }
        }
        catch
        {
            // 新进程启动失败：当前实例继续可用（导入的配置在下次手动启动时生效）
        }
    }

    // ---------- 复位 ----------

    [RelayCommand]
    private void ResetAll()
    {
        // 引擎运行中被梯级驱动的地址会在下一扫描周期回写，确认与提示需如实说明
        bool engineRunning = LadderEngine.IsRunning;
        string message = engineRunning
            ? "确定将 PLC 四个数据区的全部值复位为 0 吗？\n\n注意：梯形图引擎运行中，被梯级驱动的地址将在下一扫描周期被重新写入。"
            : "确定将 PLC 四个数据区的全部值复位为 0 吗？";
        if (!_dialogs.Confirm(message, "复位数据", ConfirmKind.Warning))
        {
            return;
        }
        _store.ResetAll();
        HintText = engineRunning
            ? "已复位：四区数据清零（引擎运行中，梯级驱动的地址将随扫描回写）"
            : "已复位：四区数据全部清零";
    }
}
