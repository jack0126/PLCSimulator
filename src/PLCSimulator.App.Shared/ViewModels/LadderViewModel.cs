using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 梯形图视图模型：维护具名集合列表（新建/删除/重命名/切换打开），表格化编辑当前集合的梯级，
/// 启停扫描引擎（所有集合同时参与扫描）、XML 文件存取、导通状态回显。
/// 集合编辑/重命名只标记未保存（IsDirty，列表项名称前显示星号），由梯级工具栏的"保存"按钮手动持久化到
/// %AppData%\PLCSimulator\Ladders\&lt;集合名&gt;.xml（启动时自动载入）。
/// 扫描随主窗口"启动/停止"联动；引擎运行期间锁定结构与集合编辑（运行中锁定地址）。
/// 本类按职责拆分为多个 partial 文件：集合与持久化（LadderViewModel.Collections.cs）、
/// 变量定义区（LadderViewModel.Variables.cs）、梯级编辑（LadderViewModel.Rungs.cs）、
/// 单元格编辑（LadderViewModel.CellEditing.cs）；
/// 单元格/梯级/集合的 VM 类型见同目录 LadderCellViewModel / LadderRungViewModel / LadderCollectionViewModel。
/// </summary>
public partial class LadderViewModel : ObservableObject
{
    private readonly LadderEngine _engine;
    private readonly List<LadderProgram> _programs;
    private readonly IStatusReporter _reporter;
    private readonly IDialogService _dialogs;

    /// <summary>集合列表（引擎扫描对象，与 Collections 同步增删）。</summary>
    public IReadOnlyList<LadderProgram> Programs => _programs;

    /// <summary>集合视图模型列表（与 <see cref="Programs"/> 一一对应，左侧列表数据源）。</summary>
    public ObservableCollection<LadderCollectionViewModel> Collections { get; } = new();

    /// <summary>当前选中集合的梯级编辑表格（切换集合时重建）。</summary>
    public ObservableCollection<LadderRungViewModel> Rungs { get; } = new();

    /// <summary>引擎由本视图模型创建（持有集合列表），供主窗口接线地址锁定与关窗清理。</summary>
    public LadderEngine Engine => _engine;

    /// <summary>当前选中的梯级行（删除梯级目标）。</summary>
    [ObservableProperty]
    private LadderRungViewModel? _selectedRung;

    /// <summary>当前选中集合（切换即重建梯级表格）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanSaveSelected))]
    private LadderCollectionViewModel? _selectedCollection;

    /// <summary>当前挂接脏标记监听的原选中集合（订阅其 IsDirty 变化以刷新 CanSaveSelected）。</summary>
    private LadderCollectionViewModel? _dirtyWatched;

    partial void OnSelectedCollectionChanged(LadderCollectionViewModel? value)
    {
        if (_dirtyWatched is { } old)
        {
            old.PropertyChanged -= OnWatchedCollectionDirtyChanged;
        }
        _dirtyWatched = value;
        if (value is { } item)
        {
            item.PropertyChanged += OnWatchedCollectionDirtyChanged;
        }
        ReloadCommand.NotifyCanExecuteChanged();
        RebuildRungs();
        RebuildVariables();
    }

    private void OnWatchedCollectionDirtyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LadderCollectionViewModel.IsDirty))
        {
            OnPropertyChanged(nameof(CanSaveSelected));
            ReloadCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>当前选中集合是否有未保存修改（工具栏"保存"按钮常显，仅可保存时启用）。</summary>
    public bool CanSaveSelected => SelectedCollection?.IsDirty == true;

    /// <summary>是否已选中集合（控制增删梯级等命令可用性）。</summary>
    public bool HasSelection => SelectedCollection is not null;

    /// <summary>扫描引擎是否运行中（运行期间锁定结构与集合编辑）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddRungCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRungCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewCollectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCollectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveRungCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveCellCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddVariableCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteVariableCommand))]
    private bool _isEngineRunning;

    /// <summary>工具栏扫描周期信息：设定周期；运行中另显示单次扫描耗时（启动以来平均值）。</summary>
    [ObservableProperty]
    private string _scanInfoText = $"扫描周期 {LadderEngine.TickMs}ms";

    /// <summary>创建扫描引擎与共享集合列表，并订阅梯级故障自动停用提示。</summary>
    public LadderViewModel(PlcDataStore store, IStatusReporter reporter, IDialogService dialogs)
    {
        _programs = [];
        _engine = new LadderEngine(store, _programs);
        _reporter = reporter;
        _dialogs = dialogs;
        _engine.RungFaulted += (programIndex, rungIndex, ex) =>
        {
            string name = programIndex < Collections.Count ? Collections[programIndex].Name : $"集合{programIndex + 1}";
            _reporter.Report($"集合「{name}」梯级 {rungIndex + 1} 执行异常，已自动停用：{ex.Message}");
            if (programIndex < Programs.Count && Programs[programIndex] == SelectedCollection?.Model
                && rungIndex < Rungs.Count)
            {
                Rungs[rungIndex].RaiseEnabledChanged();
            }
        };
        // 面板记法前缀改名后重建梯级表格与变量区，刷新地址显示文案；
        // 重建前记录选中标识、重建后恢复，避免刷新丢失选中态（集合切换仍走原首行选中行为）
        Notation.Changed += () =>
        {
            int rungIndex = SelectedRung is null ? -1 : Rungs.IndexOf(SelectedRung);
            LadderVariable? selectedVariable = SelectedVariable?.Model;
            RebuildRungs();
            RebuildVariables();
            if (rungIndex >= 0 && rungIndex < Rungs.Count)
            {
                SelectedRung = Rungs[rungIndex];
            }
            if (selectedVariable is { } model)
            {
                SelectedVariable = Variables.FirstOrDefault(v => v.Model == model);
            }
        };
    }

    private bool CanEditStructure() => !IsEngineRunning;

    /// <summary>添加变量要求：非运行期且底部变量定义区处于展开状态。</summary>
    private bool CanAddVariable() => CanEditStructure() && IsVariablesOpen;

    /// <summary>状态栏文本输出（变量行 VM 编辑校验提示共用）。</summary>
    internal void Report(string message) => _reporter.Report(message);

    /// <summary>主窗口“启动”联动调用：随 TCP 服务同步启动扫描，全部集合参与；connectivityPrechecked 为 true 时
    /// 信任调用方刚做过连通性预检、跳过引擎内重复校验（主窗口启动路径专用），否则引擎先做连通性校验，
    /// 存在连不通的路线即取消启动并弹窗列出原因；通过后分配变量地址并解析 $引用（无法解析的梯级自动停用
    /// 并以文本返回），无梯级时静默跳过。返回引擎是否已启动（或无需启动）。</summary>
    public bool StartWithServer(bool connectivityPrechecked = false)
    {
        int totalRungs = _programs.Sum(p => p.Rungs.Count);
        if (IsEngineRunning || totalRungs == 0)
        {
            return true;
        }
        List<string> errors = _engine.Start(connectivityPrechecked);
        if (!_engine.IsRunning)
        {
            // 连通性校验未通过：引擎未启动，取消扫描联动
            AlertConnectivityCancelled("梯形图", "启动", errors);
            return false;
        }
        if (errors.Count > 0)
        {
            foreach (string error in errors)
            {
                _reporter.Report(error);
            }
            RebuildRungs(); // 同步被自动停用梯级的复选框显示
        }
        IsEngineRunning = true;
        _reporter.Report($"梯形图引擎已启动（{Collections.Count} 个集合 / {totalRungs} 个梯级）");
        return true;
    }

    /// <summary>主窗口“停止”联动调用：同步停止扫描。</summary>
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

    /// <summary>主窗口 200ms 定时器调用：刷新当前打开集合的导通高亮与扫描周期信息。</summary>
    public void Refresh()
    {
        ScanInfoText = _engine.IsRunning
            ? $"扫描周期 {LadderEngine.TickMs}ms · 单次扫描耗时 {_engine.AvgScanMs:F2}ms"
            : $"扫描周期 {LadderEngine.TickMs}ms";
        LadderScanResult[][] results = _engine.SnapshotResults();
        int programIndex = SelectedCollection is { } col ? Collections.IndexOf(col) : -1;
        LadderScanResult[] programResults = programIndex >= 0 && programIndex < results.Length
            ? results[programIndex]
            : Array.Empty<LadderScanResult>();
        for (int i = 0; i < Rungs.Count; i++)
        {
            LadderRungViewModel rung = Rungs[i];
            LadderScanResult? scan = i < programResults.Length ? programResults[i] : null;
            for (int s = 0; s < rung.Cells.Length; s++)
            {
                LadderCellViewModel cell = rung.Cells[s];
                // 连线格高亮取该列竖线电流（成员梯级停用时竖线仍从其位置通过）
                cell.IsLit = scan is not null && (cell.IsWire ? scan.WireLit[s] : scan.SlotLit[s]);
            }
            rung.Output.IsLit = scan?.OutputLit ?? false;
        }
    }
}
