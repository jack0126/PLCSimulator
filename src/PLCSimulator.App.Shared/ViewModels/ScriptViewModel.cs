using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Scripting;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// Lua 脚本视图模型：单脚本模型（脚本文件 %AppData%\PLCSimulator\scripts.lua，启动时自动载入，
/// 无文件时建示例并落盘），代码编辑直接绑定 <see cref="Script"/> 模型，启停脚本引擎（随主窗口
/// "启动/停止"联动），启用开关在脚本页顶部（唯一入口，运行期切换即时生效；引擎故障自动停用后
/// 勾选显示由主窗口 200ms Tick 差量同步），print 输出经 ScriptLogService 进入底部日志区"脚本控制台"卡片。
/// </summary>
public partial class ScriptViewModel : ObservableObject
{
    private const string ScriptName = "scripts";

    private readonly LuaScriptEngine _engine;
    private readonly List<LuaScript> _scripts;
    /// <summary>settings.json 写盘委托（启用勾选切换后立即持久化，重启经 LoadSettings 恢复）。</summary>
    private readonly Action _persistSettings;
    private readonly IStatusReporter _reporter;
    /// <summary>UI 线程派发器（构造期捕获）：脚本故障可由写入者线程触发，落盘与状态更新统一切回 UI 线程。</summary>
    private readonly UiDispatcher _ui = UiDispatcher.Capture();
    private readonly ScriptLogService _log = new();

    /// <summary>唯一脚本模型（代码编辑器数据源，引擎执行对象）。</summary>
    public LuaScript Script { get; }

    /// <summary>引擎由本视图模型创建（持有脚本列表），供主窗口关窗清理。</summary>
    public LuaScriptEngine Engine => _engine;

    /// <summary>脚本控制台日志收集器（底部日志区"脚本控制台"卡片数据源）。</summary>
    public ScriptLogService Log => _log;

    /// <summary>是否启用脚本（脚本页顶部勾选是唯一开关，直接驱动；引擎故障自动停用改模型后由
    /// <see cref="Refresh"/> 轮询差量同步回本属性）：运行期切换即时生效（引擎拉起/打断脚本线程），
    /// 停止时仅作下次启动标记。</summary>
    public bool Enabled
    {
        get => Script.Enabled;
        set
        {
            if (Script.Enabled == value)
            {
                return;
            }
            Script.Enabled = value;
            _engine.SetScriptEnabled(Script, value);
            _enabledShown = value;
            OnPropertyChanged(nameof(Enabled));
            NotifyActive();
            if (!SuppressPersist)
            {
                _persistSettings(); // 启用状态随 settings.json 持久化，重启后恢复脚本页勾选
            }
        }
    }

    /// <summary>加载期挂起落盘开关（MainWindowViewModel.LoadSettings 期间置位）：Enabled 的即时落盘会以
    /// 未加载完的内存状态覆盖 settings.json，对齐 Panel/_suppressPersist、Mcp/_applying 惯例。</summary>
    public bool SuppressPersist { get; set; }

    /// <summary>脚本是否正在执行（引擎运行且已启用）：驱动脚本页状态胶囊高亮。</summary>
    public bool IsScriptActive => IsEngineRunning && Script.Enabled;

    /// <summary>脚本文件完整路径（编辑器页脚文件标识的 ToolTip）。</summary>
    public string ScriptFilePath => ScriptStore.FilePath;

    /// <summary>编辑器代码绑定入口：逐键同步到脚本模型；一有改动即置脏（不做全文比对）。</summary>
    public string Code
    {
        get => Script.Code;
        set
        {
            if (Script.Code == value)
            {
                return;
            }
            Script.Code = value;
            OnPropertyChanged(nameof(Code));
            SetDirty(true);
        }
    }

    /// <summary>代码是否已修改未保存（编辑器一有改动即置脏，保存成功后清除；删回原文仍保持星号，
    /// 与常见编辑器"已修改"标记语义一致）。</summary>
    public bool IsDirty => _isDirty;

    /// <summary>编辑器页脚显示的文件名：修改未保存时前缀星号（*scripts.lua）。</summary>
    public string FileDisplayName => _isDirty ? "*" + ScriptFileName : ScriptFileName;

    private const string ScriptFileName = "scripts.lua";
    private bool _isDirty;

    private void SetDirty(bool dirty)
    {
        if (_isDirty == dirty)
        {
            return;
        }
        _isDirty = dirty;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(FileDisplayName));
        SaveScriptCommand.NotifyCanExecuteChanged();
        UndoScriptCommand.NotifyCanExecuteChanged();
    }

    /// <summary>脚本 API 速查（脚本页顶部「?」标签的悬停提示，多行展示全部内置函数与关键语义）。</summary>
    public string ApiSummary { get; } = """
        说明：
        脚本主体执行完毕后订阅仍生效；取消勾选「启用脚本」或点「停止」才清理虚拟机与订阅；执行异常自动停用
        数据读写（地址 0 基；区号 type：ci=0 线圈 / di=1 离散输入 / ir=3 输入寄存器 / hr=4 保持寄存器）
        API：
        print(...) —— 输出进"脚本控制台"
        read_port(type, addr) —— 位区返回 true/false，寄存器区返回 0~65535
        write_port(type, addr, value) —— ci/di 接受 bool 或数值（非零为真），ir/hr 数值截取到 0~65535
        wait_ms(ms) —— 阻塞当前脚本线程（等价 sleep，不影响其他脚本；停止时被打断）
        subscribe_port(type, addr, fn) —— 端口值变化时回调 fn(type, addr, value)，新值位区为 bool、寄存器区为数值；回调应轻量
        unsubscribe_port(type, addr) —— 取消该端口订阅
        """;

    // 已通知 UI 的启用/活跃状态（模型无变更通知，引擎自动停用改模型后由 Refresh 差量补发）
    private bool _enabledShown;
    private bool _activeShown;

    partial void OnIsEngineRunningChanged(bool value) => NotifyActive();

    private void NotifyActive()
    {
        bool active = IsEngineRunning && Script.Enabled;
        if (active != _activeShown)
        {
            _activeShown = active;
            OnPropertyChanged(nameof(IsScriptActive));
        }
    }

    /// <summary>脚本引擎是否运行中（随主启停联动）。</summary>
    [ObservableProperty]
    private bool _isEngineRunning;

    /// <summary>脚本页状态行：脚本引擎状态（订阅回调由端口写入事件直接触发，无轮询周期）。</summary>
    [ObservableProperty]
    private string _statusText = "端口变化即时触发";

    public ScriptViewModel(PlcDataStore store, IStatusReporter reporter, Action persistSettings)
    {
        _scripts = [];
        Script = new LuaScript { Name = ScriptName };
        _scripts.Add(Script);
        _engine = new LuaScriptEngine(store, _scripts);
        _reporter = reporter;
        _persistSettings = persistSettings;
        _engine.ScriptFaulted += (_, _, ex) =>
        {
            // 可能在写入者线程（端口回调故障）或脚本线程（主体故障）触发：
            // 状态提示与 settings.json 落盘统一切回 UI 线程，避免与 UI 线程的周期保存并发写同一临时文件
            _ui.Post(() =>
            {
                _reporter.Report($"脚本执行异常，已自动停用：{ex.Message}");
                _log.Log(ScriptName, $"执行异常，已自动停用：{ex.Message}");
                // 引擎已置 Model.Enabled=false，脚本页顶部勾选显示由主窗口 200ms Tick 同步刷新
                _persistSettings(); // 故障停用状态同步落盘，避免重启后又自动启用
            });
        };
        _engine.LogEmitted += (_, _, text) => _log.Log(ScriptName, text);
        LoadFromDisk();
        _enabledShown = Script.Enabled;
    }

    /// <summary>启动时载入 scripts.lua；无文件时建示例代码并落盘（示例默认不启用：其会写线圈演示 API，
    /// 避免用户未感知即自动改写数据区，需勾选"启用脚本"后生效）。</summary>
    public void LoadFromDisk()
    {
        string? code = ScriptStore.Load();
        Script.Code = code ?? SampleCode;
        if (code is null)
        {
            Script.Enabled = false;
            // 构造期（绑定建立前）直接置字段：示例代码落盘失败时视为未保存（页脚文件名显示星号）
            _isDirty = !Persist(Script.Code);
        }
        else
        {
            _isDirty = false;
        }
    }

    /// <summary>保存按钮命令：把当前代码落盘（运行中也可保存；重新启用脚本即以当前代码执行）。
    /// 仅在脚本被修改未保存（IsDirty）时可点击，否则禁用。</summary>
    [RelayCommand(CanExecute = nameof(CanSaveScript))]
    private void SaveScript()
    {
        if (Persist(Script.Code))
        {
            MarkSaved();
            _reporter.Report($"已保存脚本到 {ScriptStore.FilePath}");
        }
    }

    /// <summary>保存按钮可用条件：代码有修改未保存（撤消按钮同条件——无修改可撤消时禁用）。</summary>
    private bool CanSaveScript() => _isDirty;

    /// <summary>撤消按钮命令：丢弃未保存的修改，从 scripts.lua 重新载入代码到编辑器并清除脏标记
    /// （运行中的脚本线程不受影响，其持有的是启动时的代码副本）。文件不存在或读取失败时仅报告，不改编辑器。</summary>
    [RelayCommand(CanExecute = nameof(CanSaveScript))]
    private void UndoScript()
    {
        string? code = ScriptStore.Load();
        if (code is null)
        {
            _reporter.Report($"撤消失败：脚本文件 {ScriptStore.FilePath} 不存在或无法读取");
            return;
        }
        // 绕开 Code 属性入口直接回写模型：恢复文件内容后应处于已保存的干净状态
        Script.Code = code;
        OnPropertyChanged(nameof(Code));
        SetDirty(false);
        _reporter.Report($"已丢弃未保存的修改，从 {ScriptStore.FilePath} 重新载入脚本");
    }

    /// <summary>落盘脚本；失败返回 false 并报告（调用方保持状态等待重试）。</summary>
    private bool Persist(string code)
    {
        string? error = ScriptStore.Save(code);
        if (error is not null)
        {
            _reporter.Report($"脚本保存失败：{error}");
            return false;
        }
        return true;
    }

    /// <summary>导出设置前调用：把当前编辑器代码落盘，保证导出的 zip 含最新脚本（失败经状态行报告，不阻断导出）。</summary>
    public void PersistScript()
    {
        if (Persist(Script.Code))
        {
            MarkSaved();
        }
    }

    /// <summary>落盘成功后清除脏标记，页脚文件名去掉星号。</summary>
    private void MarkSaved() => SetDirty(false);

    /// <summary>消费"脚本控制台有新日志"标志（主窗口 200ms 轮询调用）。</summary>
    public bool ConsumeNewLogsFlag() => _log.ConsumeNew();

    [RelayCommand]
    private void ClearLogs() => _log.Clear();

    /// <summary>主窗口"启动"联动调用：脚本未启用时跳过执行，返回 true（引擎仍随启停联动）。</summary>
    public bool StartWithServer()
    {
        if (IsEngineRunning)
        {
            return true;
        }
        _engine.Start();
        if (!_engine.IsRunning)
        {
            return false;
        }
        IsEngineRunning = true;
        _reporter.Report(Script.Enabled ? "脚本引擎已启动" : "脚本引擎已启动（脚本未启用）");
        return true;
    }

    /// <summary>主窗口"停止"联动调用：同步停止引擎。</summary>
    public async Task StopWithServerAsync()
    {
        if (!IsEngineRunning)
        {
            return;
        }
        await _engine.StopAsync();
        IsEngineRunning = false;
        Refresh();
    }

    /// <summary>主窗口 200ms 定时器调用：刷新状态行，并差量同步页顶启用勾选与状态胶囊。</summary>
    public void Refresh()
    {
        if (Script.Enabled != _enabledShown)
        {
            _enabledShown = Script.Enabled;
            OnPropertyChanged(nameof(Enabled));
        }
        NotifyActive();
        StatusText = _engine.IsRunning
            ? $"端口变化即时触发 · 脚本{(Script.Enabled ? "已启用" : "未启用")}"
            : "端口变化即时触发";
    }

    /// <summary>示例代码（演示 print 输出、数据读写与等待）。</summary>
    private const string SampleCode = """
        -- 示例：线圈 0 置位后等待 1 秒复位，循环往复；print 输出进"脚本控制台"
        -- read_port(type, addr) / write_port(type, addr, value)，type：ci=0 线圈 / di=1 离散输入 / ir=3 输入寄存器 / hr=4 保持寄存器
        
        local port_changed = function(type, addr, value)
            print("port_changed", type, addr, value)
            -- unsubscribe_port(type, addr, port_changed)
        end
        subscribe_port(1, 0, port_changed)

        while true do
            write_port(0, 0, true)
            print("线圈0 已置位，当前 hr0 = " .. read_port(4, 0))
            wait_ms(1000)
            write_port(0, 0, false)
            print("线圈0 已复位")
            wait_ms(1000)
        end
        """;
}
