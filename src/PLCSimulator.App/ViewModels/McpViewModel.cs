using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>MCP 服务视图模型：随主“启动/停止”联动的服务生命周期、监听地址配置与接入端点文案（日志由 McpLogViewModel 承载，本类仅注入给服务主机）。</summary>
public partial class McpViewModel : ObservableObject
{
    private readonly PlcDataStore _store;
    private readonly IPanelSnapshotProvider _panel;
    private readonly LadderEngine _engine;
    private readonly IStatusReporter _reporter;
    private readonly Func<bool> _isServerRunning;
    private readonly Mcp.McpServiceHost _host = new();
    private readonly Mcp.McpLogService _log;

    /// <summary>注入数据源、面板快照、梯形图引擎、状态上报、主服务运行判定委托与日志服务（后两者分别供提示播报与启停联动使用）。</summary>
    public McpViewModel(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine,
        IStatusReporter reporter, Func<bool> isServerRunning, Mcp.McpLogService log)
    {
        _store = store;
        _panel = panel;
        _engine = engine;
        _reporter = reporter;
        _isServerRunning = isServerRunning;
        _log = log;
        Notation.Changed += RefreshNotationTexts;
    }

    /// <summary>运行中 MCP 服务的端口名快照；未运行时为 null（文案回落到当前配置，即下次启动将用的名字）。</summary>
    private CommPointAreas? _runningAreas;

    // 记法文案取词：运行中用服务启动快照（与 PlcPanelTools 实际寻址同源），停止时用当前配置预览
    private string InName => _runningAreas?.InputName ?? Notation.Input;
    private string OutName => _runningAreas?.OutputName ?? Notation.Output;
    private string IrName => _runningAreas?.IrName ?? Notation.InputRegister;
    private string HrName => _runningAreas?.HrName ?? Notation.HoldingRegister;

    /// <summary>只读点位说明文案（MCP 服务页，运行中为服务快照端口名）。</summary>
    public string NotationReadonlyText => $"{InName} 输入端口 / {IrName} 输入寄存器";

    /// <summary>可读写点位说明文案（MCP 服务页，运行中为服务快照端口名）。</summary>
    public string NotationReadWriteText => $"{OutName} 输出端口 / {HrName} 保持寄存器";

    /// <summary>面板记法示例文案（MCP 服务页，运行中为服务快照端口名）。</summary>
    public string NotationAddressText => $"{InName}00 / {OutName}00 / {IrName}00 / {HrName}00";

    /// <summary>区前缀改名后刷新三处记法文案（服务运行中快照不变，停止时预览当前配置）。</summary>
    private void RefreshNotationTexts()
    {
        OnPropertyChanged(nameof(NotationReadonlyText));
        OnPropertyChanged(nameof(NotationReadWriteText));
        OnPropertyChanged(nameof(NotationAddressText));
    }

    /// <summary>同步宿主实际生效快照并重发记法文案通知（启停/重启返回后调用；宿主未运行时为 null）。</summary>
    private void SetRunningAreas(CommPointAreas? areas)
    {
        _runningAreas = areas;
        RefreshNotationTexts();
    }

    /// <summary>构造期载入已保存配置的守卫：置位期间属性变更只同步值与通知，不触发启停联动。</summary>
    private bool _applying;

    /// <summary>载入已保存配置（主 VM 构造期 LoadSettings 调用）：赋值不触发启停联动，
    /// 守卫收敛在本类内部，无外部“先装配后接线”的调用时序契约。</summary>
    public void ApplySavedSettings(bool enabled, bool listenLocalOnly)
    {
        _applying = true;
        try
        {
            Enabled = enabled;
            ListenLocalOnly = listenLocalOnly;
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>是否启用 MCP 服务（配置页勾选；启用后随主“启动/停止”同步开关，接入范围由 <see cref="ListenLocalOnly"/> 决定）。</summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>MCP 服务是否仅监听 127.0.0.1（配置页勾选；取消后监听 0.0.0.0，局域网可接入）。</summary>
    [ObservableProperty]
    private bool _listenLocalOnly = true;

    /// <summary>MCP 服务是否运行中。</summary>
    [ObservableProperty]
    private bool _isRunning;

    /// <summary>MCP 接入地址（Streamable HTTP，随“仅本机”勾选变化）。</summary>
    public string Endpoint => Mcp.McpServiceHost.BuildEndpoint(ListenLocalOnly);

    /// <summary>旧版 HTTP+SSE 传输接入地址（部分客户端需先开 SSE 流时使用）。</summary>
    public string SseEndpoint => Endpoint.Replace("/mcp", "/sse");

    /// <summary>MCP 接入方式说明（MCP服务页副标题）。</summary>
    public string AccessHint => ListenLocalOnly
        ? "Streamable HTTP · 仅本机 127.0.0.1 可接入"
        : "Streamable HTTP · 已开放局域网接入（监听 0.0.0.0）";

    partial void OnListenLocalOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(SseEndpoint));
        OnPropertyChanged(nameof(AccessHint));
        // 运行中改监听地址立即重启生效（与梯形图开关的即时语义一致）；构造期载入仅同步文案不重启
        if (!_applying && _host.IsRunning)
        {
            _ = RestartAsync();
        }
    }

    partial void OnEnabledChanged(bool value)
    {
        if (_applying)
        {
            return; // 构造期载入只同步值，不触发启停
        }
        // 与梯形图开关同语义：勾选且服务运行中立即启动；取消勾选立即停止
        if (value)
        {
            if (_isServerRunning())
            {
                _ = ApplyAsync(true);
            }
        }
        else if (_host.IsRunning)
        {
            // 服务未运行时取消勾选仅同步配置，不触发停止与提示
            _ = ApplyAsync(false);
        }
    }

    /// <summary>启停/重启前在 UI 线程捕获面板端口名与点位数快照（与三通道 CommPointAreas 约定一致）。</summary>
    private CommPointAreas CaptureAreas() => CommChannelViewModelBase.CapturePanelAreas(_panel);

    private async Task ApplyAsync(bool enable)
    {
        try
        {
            if (enable)
            {
                await _host.StartAsync(_store, _panel, _engine, CaptureAreas(), ListenLocalOnly, _log);
                SetRunningAreas(_host.ActiveAreas);
                IsRunning = true;
                _reporter.Report($"MCP 服务已启动：{Endpoint}");
            }
            else
            {
                await _host.StopAsync();
                SetRunningAreas(_host.ActiveAreas);
                IsRunning = false;
                _reporter.Report("MCP 服务已停止");
            }
        }
        catch (Exception ex)
        {
            IsRunning = _host.IsRunning;
            SetRunningAreas(_host.ActiveAreas);
            _reporter.Report($"MCP 服务{(enable ? "启动" : "停止")}失败：{ex.Message}");
        }
    }

    private async Task RestartAsync()
    {
        try
        {
            // 目标状态判定收敛在 host 的 gate 内：主停止流程排队后此处自动跳过，不会复活
            await _host.RestartAsync(_store, _panel, _engine, CaptureAreas(), ListenLocalOnly, _log);
            IsRunning = _host.IsRunning;
            SetRunningAreas(_host.ActiveAreas);
            if (IsRunning)
            {
                _reporter.Report($"MCP 服务已重启：{Endpoint}");
            }
        }
        catch (Exception ex)
        {
            IsRunning = _host.IsRunning;
            SetRunningAreas(_host.ActiveAreas);
            _reporter.Report($"MCP 服务重启失败：{ex.Message}");
        }
    }

    /// <summary>主服务启动且已勾选启用时调用；失败仅提示，不阻断 TCP（与 RTU 语义一致）。</summary>
    public async Task StartWithServerAsync()
    {
        try
        {
            await _host.StartAsync(_store, _panel, _engine, CaptureAreas(), ListenLocalOnly, _log);
            SetRunningAreas(_host.ActiveAreas);
            IsRunning = true;
        }
        catch (Exception ex)
        {
            _reporter.Report($"MCP 服务启动失败：{ex.Message}");
        }
    }

    /// <summary>主服务停止时调用：无条件置目标状态为停止，阻止排队中的重启复活。</summary>
    public async Task StopWithServerAsync()
    {
        await _host.StopAsync();
        SetRunningAreas(_host.ActiveAreas);
        IsRunning = false;
    }

    /// <summary>关窗清理：同步停止服务，避免进程存活期间端口残留占用；失败忽略，进程退出由系统回收。</summary>
    public void Shutdown()
    {
        try
        {
            Task.Run(() => _host.StopAsync()).GetAwaiter().GetResult();
            IsRunning = false;
            SetRunningAreas(_host.ActiveAreas);
        }
        catch
        {
            // 关窗清理失败忽略
        }
    }
}
