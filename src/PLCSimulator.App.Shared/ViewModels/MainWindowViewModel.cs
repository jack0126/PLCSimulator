using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.App.ViewModels;

/// <summary>主窗口视图模型：通讯通道（Modbus TCP/RTU 等）/梯形图/MCP 的启停编排、连接设置持久化与子视图模型组合根。</summary>
public partial class MainWindowViewModel : ObservableObject, IStatusReporter, IAddressLockProvider
{
    private readonly PlcDataStore _store = new();
    private readonly TrafficLog _trafficLog = new();
    private readonly IDialogService _dialogs;
    private readonly Action _shutdownApplication;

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
        // Lua 脚本引擎与单脚本模型由 ScriptViewModel 创建，随主启停联动
        Script = new ScriptViewModel(_store, this, SaveSettings);
        // 底部日志区两张卡片各自的 VM；MCP 日志服务实例同时注入 MCP 服务 VM 供主机记录
        CommLog = new CommLogViewModel(_trafficLog);
        McpLog = new McpLogViewModel();
        // 通讯通道 VM：每种通讯方式一个实现，统一经 Channels 列表编排启停/状态/配置（新增协议在此追加）
        Tcp = new ModbusTcpViewModel(_store, _trafficLog, this);
        Rtu = new RtuViewModel(_store, _trafficLog, this);
        Mqtt = new MqttViewModel(_store, _trafficLog, this, Panel);
        OpcUa = new OpcUaViewModel(_store, this, Panel);
        Enip = new EnipViewModel(_store, this, Panel);
        Channels = [Tcp, Rtu, Mqtt, OpcUa, Enip];
        // MCP 服务生命周期由 McpViewModel 管理，随主“启动/停止”联动
        Mcp = new McpViewModel(_store, Panel, LadderEngine, this, () => IsRunning, McpLog.Service);
        // 工具栏视图模型：启停委托回调本 VM 的编排逻辑，快照/设置导入导出/主题/设置入口自持
        Toolbar = new ToolbarViewModel(_store, LadderEngine, this,
            StartAsync, StopAsync, CanStart, CanStop, SaveSettings, Script.PersistScript, dialogs, () => dialogs.ShowSettings(this), RestartApp, () => !IsRunning,
            () => Ladder.HasUnsavedChanges);
        // 四区表格各有一个专属子类 VM（区域与标题在子类构造中固定），梯形图运行期间写入的地址视为锁定，手动编辑给出提示而非静默覆盖
        Coils = new CoilsViewModel(_store, this, this);
        DiscreteInputs = new DiscreteInputsViewModel(_store, this, this);
        InputRegisters = new InputRegistersViewModel(_store, this, this);
        HoldingRegisters = new HoldingRegistersViewModel(_store, this, this);
        Areas = [Coils, DiscreteInputs, InputRegisters, HoldingRegisters];
        // 任一通道运行状态变化影响连接设置可编辑性与状态栏，统一在此回传通知
        foreach (ICommChannelViewModel channel in Channels)
        {
            channel.PropertyChanged += OnChannelPropertyChanged;
        }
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

    /// <summary>Lua 脚本视图模型（脚本页数据源，引擎随主启停联动）。</summary>
    public ScriptViewModel Script { get; }

    /// <summary>梯形图编辑器视图模型（梯形图页数据源，自持集合列表并供引擎扫描）。</summary>
    public LadderViewModel Ladder { get; }

    /// <summary>MCP 服务视图模型（MCP服务页与配置页 MCP 卡片的数据源）。</summary>
    public McpViewModel Mcp { get; }

    /// <summary>Modbus TCP 服务视图模型（配置页 TCP 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public ModbusTcpViewModel Tcp { get; }

    /// <summary>Modbus RTU 串口服务视图模型（配置页 RTU 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public RtuViewModel Rtu { get; }

    /// <summary>MQTT 通道视图模型（配置页 MQTT 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public MqttViewModel Mqtt { get; }

    /// <summary>OPC UA 通道视图模型（配置页 OPC-UA 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public OpcUaViewModel OpcUa { get; }

    /// <summary>EtherNet/IP 通道视图模型（配置页 EtherNet-IP 卡片的数据源，启停随主“启动/停止”联动）。</summary>
    public EnipViewModel Enip { get; }

    /// <summary>通讯通道视图模型列表（启停编排、状态栏与连接设置统一按此接口驱动；新增通讯方式加入此列表即可）。</summary>
    public IReadOnlyList<ICommChannelViewModel> Channels { get; }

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

    /// <summary>状态栏运行状态文本（已停止 / 运行中等）。</summary>
    [ObservableProperty]
    private string _statusText = "已停止";

    /// <summary>状态栏统计文本（当前为 RTU CRC 错误计数，无异常时为空）。</summary>
    [ObservableProperty]
    private string _statText = "";

    /// <summary>操作提示（如地址锁定拒绝、启动失败原因）。</summary>
    [ObservableProperty]
    private string _hintText = "";

    /// <summary>任一通讯通道运行中，驱动状态胶囊圆点与底色、工具栏启停命令可用性。</summary>
    public bool IsRunning => Channels.Any(c => c.IsRunning);

    /// <summary>全部通道停止后才允许修改连接类配置（各通道启用开关与连接参数），这些值在启动时一次性读取，运行中改值不会生效。</summary>
    public bool CanEditConnectionSettings => !IsRunning;

    /// <summary>关窗清理已开始：通道在后台线程停止时 IsRunning 变化不再回刷 UI（命令刷新须 UI 线程，窗口已在关闭）。</summary>
    private bool _shutdownStarted;

    /// <summary>通道 IsRunning 变化统一回传：刷新运行态派生属性与依赖方（面板标签、工具栏命令）。</summary>
    private void OnChannelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shutdownStarted)
        {
            return;
        }
        if (e.PropertyName == nameof(ICommChannelViewModel.IsRunning))
        {
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(CanEditConnectionSettings));
            Panel.CanEditLabel = !IsRunning;
            Toolbar.RefreshConnectionCommands();
        }
    }

    // ---------- 通讯方式（五选一） ----------

    /// <summary>通讯方式下拉候选（配置页数据源，五选一互斥）。</summary>
    public sealed record CommModeOption(CommMode Mode, string Label);

    /// <summary>当前通讯方式：Modbus-TCP / Modbus-RTU / MQTT / OPC-UA / EtherNet-IP 五选一，切换时同步各通道启用标记。</summary>
    [ObservableProperty]
    private CommMode _commMode = CommMode.ModbusTcp;

    /// <summary>通讯方式下拉候选列表。</summary>
    public IReadOnlyList<CommModeOption> CommModeOptions { get; } =
    [
        new(CommMode.ModbusTcp, "Modbus-TCP"),
        new(CommMode.ModbusRtu, "Modbus-RTU"),
        new(CommMode.Mqtt, "MQTT"),
        new(CommMode.OpcUa, "OPC-UA"),
        new(CommMode.EtherNetIp, "EtherNet-IP"),
    ];

    partial void OnCommModeChanged(CommMode value) => ApplyCommMode(value);

    /// <summary>五选一互斥：仅所选通道置为启用，其余通道参数保留但停用（不随“启动/停止”开启）。</summary>
    private void ApplyCommMode(CommMode value)
    {
        Tcp.Enabled = value == CommMode.ModbusTcp;
        Rtu.Enabled = value == CommMode.ModbusRtu;
        Mqtt.Enabled = value == CommMode.Mqtt;
        OpcUa.Enabled = value == CommMode.OpcUa;
        Enip.Enabled = value == CommMode.EtherNetIp;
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

    /// <summary>底部日志区当前卡片：comm=通讯日志（默认），mcp=MCP 日志，script=脚本控制台。</summary>
    [ObservableProperty]
    private string _activeLogCard = "comm";

    [RelayCommand]
    private void SwitchLogCard(string card) => ActiveLogCard = card;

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

    /// <summary>UI 定时器（200ms）调用。</summary>
    public void Tick()
    {
        // 地址显示与表格内容始终刷新（未启动时也可手动编辑并看到回读）
        Panel.Refresh();
        Ladder.Refresh();
        Script.Refresh();
        foreach (var area in Areas)
        {
            area.Refresh(FloatWordOrder);
        }

        if (IsRunning)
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
        var parts = Channels
            .Where(c => c.IsRunning)
            .Select(c => $"{c.DisplayName} {c.StatusLabel}")
            .ToList();
        return parts.Count == 0 ? "已停止" : "运行中 · " + string.Join("  |  ", parts);
    }

    private async Task StartAsync()
    {
        // 启用梯形图时先做连通性预检：存在连不通的路线即取消整个启动（各通道与 MCP 均不启动）并列出原因；
        // 预检是启动路径的唯一校验入口，下方 StartWithServer 按 connectivityPrechecked 跳过引擎内重复校验
        if (LadderEnabled && Ladder.PrecheckConnectivity())
        {
            return;
        }

        // 各启用通道独立启动：单通道失败仅提示、不阻断其余通道（修正该通道配置后可重新点"启动"拉起未运行通道）
        var errors = new List<string>();
        foreach (ICommChannelViewModel channel in Channels)
        {
            if (!channel.Enabled)
            {
                continue;
            }
            string? error = await channel.TryStartAsync();
            if (error is not null)
            {
                errors.Add(error);
            }
        }
        if (!IsRunning)
        {
            // 五选一不变式保证恒有一个协议通道启用，通道启动失败时 errors 必非空；无错误却未运行仅属防御场景
            HintText = errors.Count > 0
                ? string.Join("；", errors)
                : "通讯服务未能启动，请检查配置页的通讯方式与连接参数";
            return;
        }
        if (errors.Count > 0)
        {
            HintText = string.Join("；", errors);
        }

        CommLog.Reset();
        StatusText = BuildStatus();

        // 启用梯形图时同步启动扫描引擎（无梯级时静默跳过）；连通性已由启动入口预检，跳过引擎内重复校验
        if (LadderEnabled)
        {
            Ladder.StartWithServer(connectivityPrechecked: true);
        }

        // Lua 脚本引擎随主启停联动（无脚本时静默跳过）
        Script.StartWithServer();

        // 启用 MCP 服务时同步启动；失败仅提示，不阻断（与通道同语义）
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
        await Script.StopWithServerAsync();
        // 无条件停止：即便此刻 host 内部已短暂为空（排队重启占用 gate），也要置目标状态为停止，阻止后续重启复活
        await Mcp.StopWithServerAsync();
        foreach (ICommChannelViewModel channel in Channels)
        {
            await channel.StopAsync();
        }
        StatusText = BuildStatus();
        StatText = "";
    }

    // ---------- 关窗清理与设置持久化 ----------

    /// <summary>关窗清理：同步停止全部通讯通道、MCP 与梯形图引擎，避免进程存活期间串口/端口残留占用。</summary>
    public void ShutdownServices()
    {
        _shutdownStarted = true;
        foreach (ICommChannelViewModel channel in Channels)
        {
            try
            {
                // 切到线程池等待，避免 UI 同步上下文下 StopAsync 续延死锁
                Task.Run(() => channel.StopAsync()).GetAwaiter().GetResult();
            }
            catch
            {
                // 关窗清理失败忽略，进程退出由系统回收
            }
        }
        Mcp.Shutdown();
        try
        {
            Task.Run(() => LadderEngine.StopAsync()).GetAwaiter().GetResult();
        }
        catch
        {
            // 关窗清理失败忽略，进程退出由系统回收
        }
        try
        {
            Task.Run(() => Script.Engine.StopAsync()).GetAwaiter().GetResult();
        }
        catch
        {
            // 关窗清理失败忽略，进程退出由系统回收
        }
    }

    private void LoadSettings()
    {
        // 加载期间挂起脚本启用的即时落盘：Enabled setter 内的 SaveSettings 会以未加载完的内存状态覆盖 settings.json（对齐 Panel/_suppressPersist 惯例）
        Script.SuppressPersist = true;
        try
        {
            SettingsStore.Settings? s = SettingsStore.Load();
            // 面板配置优先取 settings.json 的 Panel 节；缺失时一次性迁移旧版 panel.json
            Panel.ApplyConfig(s?.Panel ?? PanelViewModel.LoadLegacyFileConfig());
            if (s is null)
            {
                return;
            }
            SettingsStore.ModbusTcpConfig tcp = s.ModbusTcp ?? new();
            // 旧版可保存 " 502"/"+502" 一类脏串，而输入框过滤会在打开设置时把非法初值静默回退清空——载入时先规范化，重置发生时给出提示
            string normalizedPort = CommChannelViewModelBase.NormalizePortText(tcp.PortText, "502");
            if (normalizedPort != tcp.PortText)
            {
                HintText = $"端口配置无效（\"{tcp.PortText}\"），已重置为 {normalizedPort}";
            }
            Tcp.Enabled = tcp.Enabled;
            Tcp.PortText = normalizedPort;
            Tcp.ListenLocalOnly = tcp.ListenLocalOnly;
            SettingsStore.ModbusRtuConfig rtu = s.ModbusRtu ?? new();
            Rtu.Enabled = rtu.Enabled;
            LadderEnabled = s.LadderEnabled;
            Script.Enabled = s.ScriptEnabled; // 启用状态仍随 settings.json 持久化，唯一开关在脚本页顶部
            Mcp.ApplySavedSettings(s.McpEnabled, s.McpListenLocalOnly);
            LogCollapsed = s.LogCollapsed;
            Ladder.LastXmlDir = s.LadderDialogDir;
            Rtu.SelectedComPort = rtu.SelectedComPort; // 可用性由随后的 RefreshPorts 校验回退
            if (Rtu.BaudRates.Contains(rtu.SelectedBaudRate))
            {
                Rtu.SelectedBaudRate = rtu.SelectedBaudRate;
            }
            if (Rtu.DataBitsOptions.Contains(rtu.SelectedDataBits))
            {
                Rtu.SelectedDataBits = rtu.SelectedDataBits;
            }
            if (Rtu.ParityOptions.Contains(rtu.SelectedParity))
            {
                Rtu.SelectedParity = rtu.SelectedParity;
            }
            if (Rtu.StopBitsOptions.Contains(rtu.SelectedStopBits))
            {
                Rtu.SelectedStopBits = rtu.SelectedStopBits;
            }
            SettingsStore.MqttConfig mqtt = s.Mqtt ?? new();
            Mqtt.Enabled = mqtt.Enabled;
            Mqtt.BrokerHost = mqtt.BrokerHost;
            Mqtt.BrokerPortText = mqtt.BrokerPortText;
            Mqtt.ClientId = mqtt.ClientId;
            Mqtt.TopicPrefix = mqtt.TopicPrefix;
            Mqtt.PublishIntervalText = mqtt.PublishIntervalText;
            Mqtt.Username = mqtt.Username;
            Mqtt.Password = mqtt.Password;
            Mqtt.BuiltInBrokerEnabled = mqtt.BuiltInBrokerEnabled;
            Mqtt.BuiltInBrokerPortText = mqtt.BuiltInBrokerPortText;
            Mqtt.BuiltInBrokerListenLocalOnly = mqtt.BuiltInBrokerListenLocalOnly;
            SettingsStore.OpcUaConfig opcua = s.OpcUa ?? new();
            OpcUa.Enabled = opcua.Enabled;
            // 脏端口串规范化回退 4840
            OpcUa.PortText = CommChannelViewModelBase.NormalizePortText(opcua.PortText, "4840");
            OpcUa.ListenLocalOnly = opcua.ListenLocalOnly;
            SettingsStore.EnipConfig enip = s.Enip ?? new();
            Enip.Enabled = enip.Enabled;
            // 脏端口串规范化回退 44818
            Enip.PortText = CommChannelViewModelBase.NormalizePortText(enip.PortText, "44818");
            Enip.ListenLocalOnly = enip.ListenLocalOnly;
            // 通讯方式五选一：按持久化的各通道启用标记回推下拉选项（旧配置多个启用时按 TCP>RTU>MQTT>OPC-UA>ENIP 取先，全未启用回退 Modbus-TCP）
            bool anyCommEnabled = Tcp.Enabled || Rtu.Enabled || Mqtt.Enabled || OpcUa.Enabled || Enip.Enabled;
            CommMode = Tcp.Enabled ? CommMode.ModbusTcp
                : Rtu.Enabled ? CommMode.ModbusRtu
                : Mqtt.Enabled ? CommMode.Mqtt
                : OpcUa.Enabled ? CommMode.OpcUa
                : Enip.Enabled ? CommMode.EtherNetIp
                : CommMode.ModbusTcp;
            // 回推结果与当前值相同时属性回调不触发，这里显式对齐一次启用标记（保证五选一互斥恒成立）
            ApplyCommMode(CommMode);
            // 旧版允许各协议独立全部禁用，新模型不存在该状态：回退启用 Modbus-TCP 时给出提示，避免静默改写用户配置
            if (!anyCommEnabled)
            {
                string fallbackHint = "旧配置中各通讯协议均未启用，已按五选一模型回退为 Modbus-TCP";
                HintText = HintText.Length > 0 ? $"{HintText}；{fallbackHint}" : fallbackHint;
            }
        }
        finally
        {
            Script.SuppressPersist = false;
        }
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
            ModbusTcp = new SettingsStore.ModbusTcpConfig
            {
                Enabled = Tcp.Enabled,
                PortText = Tcp.PortText,
                ListenLocalOnly = Tcp.ListenLocalOnly,
            },
            ModbusRtu = new SettingsStore.ModbusRtuConfig
            {
                Enabled = Rtu.Enabled,
                SelectedComPort = Rtu.SelectedComPort,
                SelectedBaudRate = Rtu.SelectedBaudRate,
                SelectedDataBits = Rtu.SelectedDataBits,
                SelectedParity = Rtu.SelectedParity,
                SelectedStopBits = Rtu.SelectedStopBits,
            },
            Mqtt = new SettingsStore.MqttConfig
            {
                Enabled = Mqtt.Enabled,
                BrokerHost = Mqtt.BrokerHost,
                BrokerPortText = Mqtt.BrokerPortText,
                ClientId = Mqtt.ClientId,
                TopicPrefix = Mqtt.TopicPrefix,
                PublishIntervalText = Mqtt.PublishIntervalText,
                Username = Mqtt.Username,
                Password = Mqtt.Password,
                BuiltInBrokerEnabled = Mqtt.BuiltInBrokerEnabled,
                BuiltInBrokerPortText = Mqtt.BuiltInBrokerPortText,
                BuiltInBrokerListenLocalOnly = Mqtt.BuiltInBrokerListenLocalOnly,
            },
            OpcUa = new SettingsStore.OpcUaConfig
            {
                Enabled = OpcUa.Enabled,
                PortText = OpcUa.PortText,
                ListenLocalOnly = OpcUa.ListenLocalOnly,
            },
            Enip = new SettingsStore.EnipConfig
            {
                Enabled = Enip.Enabled,
                PortText = Enip.PortText,
                ListenLocalOnly = Enip.ListenLocalOnly,
            },
            LadderEnabled = LadderEnabled,
            ScriptEnabled = Script.Enabled,
            McpEnabled = Mcp.Enabled,
            McpListenLocalOnly = Mcp.ListenLocalOnly,
            LogCollapsed = LogCollapsed,
            LadderDialogDir = Ladder.LastXmlDir,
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

/// <summary>对外通讯方式（配置页五选一下拉，Modbus-TCP 与 Modbus-RTU 为互斥的两种独立协议）。</summary>
public enum CommMode
{
    ModbusTcp,
    ModbusRtu,
    Mqtt,
    OpcUa,
    EtherNetIp,
}
