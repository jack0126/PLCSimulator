using System.Collections.ObjectModel;
using System.IO;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// 梯形图视图模型：维护具名集合列表（新建/删除/重命名/切换打开），表格化编辑当前集合的梯级，
/// 启停扫描引擎（所有集合同时参与扫描）、XML 文件存取、导通状态回显。
/// 集合自动持久化到 %AppData%\PLCSimulator\Ladders\&lt;集合名&gt;.xml（启动时自动载入）。
/// 扫描随主窗口"启动/停止"联动；引擎运行期间锁定结构与集合编辑（运行中锁定地址）。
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

    /// <summary>当前打开的集合（切换即重建梯级表格）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private LadderCollectionViewModel? _selectedCollection;

    /// <summary>当前选中的梯级行（删除梯级目标）。</summary>
    [ObservableProperty]
    private LadderRungViewModel? _selectedRung;

    /// <summary>是否已选中集合（控制增删梯级等命令可用性）。</summary>
    public bool HasSelection => SelectedCollection is not null;

    /// <summary>扫描引擎是否运行中（运行期间锁定结构与集合编辑）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddRungCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteRungCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadXmlCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewCollectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCollectionCommand))]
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
    }

    partial void OnSelectedCollectionChanged(LadderCollectionViewModel? value) => RebuildRungs();

    /// <summary>把当前选中集合的梯级模型加载进编辑表格。</summary>
    private void RebuildRungs()
    {
        Rungs.Clear();
        if (SelectedCollection is null)
        {
            return;
        }
        foreach (var rung in SelectedCollection.Model.Rungs)
        {
            Rungs.Add(new LadderRungViewModel(this, rung));
        }
        Renumber();
        SelectedRung = Rungs.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void NewCollection()
    {
        // 从 1 起取首个未占用的计数名，避免删除中间集合后再新建产生重名
        int n = 1;
        while (Collections.Any(c => c.Name == $"集合{n}"))
        {
            n++;
        }
        var program = new LadderProgram { Name = $"集合{n}" };
        _programs.Add(program);
        var item = new LadderCollectionViewModel(program, savedName: null, onRenamed: Persist);
        Collections.Add(item);
        SelectedCollection = item;
        Persist(item);
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void DeleteCollection()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先选中要删除的集合");
            return;
        }
        if (!_dialogs.Confirm(
            $"确定删除集合「{SelectedCollection.Name}」及其全部梯级吗？",
            "删除集合",
            ConfirmKind.Question))
        {
            return;
        }
        string removed = SelectedCollection.Name;
        if (SelectedCollection.SavedName is { } file)
        {
            string? error = LadderStore.Delete(file);
            if (error is not null)
            {
                _reporter.Report($"删除集合文件 {file}.xml 失败：{error}");
            }
        }
        _programs.Remove(SelectedCollection.Model);
        Collections.Remove(SelectedCollection);
        SelectedCollection = Collections.FirstOrDefault();
        _reporter.Report($"已删除集合「{removed}」");
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void AddRung()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先新建或选中一个梯形图集合");
            return;
        }
        var rung = new LadderRungViewModel(this);
        SelectedCollection.Model.Rungs.Add(rung.Model);
        Rungs.Add(rung);
        SelectedRung = rung;
        Renumber();
        RequestPersist();
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void DeleteRung()
    {
        if (SelectedRung is null || SelectedCollection is null)
        {
            _reporter.Report("请先选中要删除的梯级");
            return;
        }
        SelectedCollection.Model.Rungs.Remove(SelectedRung.Model);
        Rungs.Remove(SelectedRung);
        SelectedRung = Rungs.LastOrDefault();
        Renumber();
        RequestPersist();
    }

    /// <summary>启动时载入 Ladders 目录下全部 XML（每个文件=一个集合，集合名取文件名）；无文件时建默认"主程序"集合。</summary>
    public void LoadFromDisk()
    {
        foreach (string path in LadderStore.EnumerateFiles())
        {
            string fileName = Path.GetFileNameWithoutExtension(path);
            LadderProgram program;
            try
            {
                (program, List<string> errors) = LadderXml.Parse(File.ReadAllText(path));
                if (program.Rungs.Count == 0 && errors.Count > 0)
                {
                    // 完全解析失败：不建集合，保留原文件供人工修复，避免后续编辑覆盖丢失
                    _reporter.Report($"梯形图文件 {Path.GetFileName(path)} 解析失败（第一条：{errors[0]}），已跳过并保持原文件不变");
                    continue;
                }
                if (errors.Count > 0)
                {
                    _reporter.Report($"梯形图文件 {Path.GetFileName(path)} 有 {errors.Count} 个问题（第一条：{errors[0]}）");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _reporter.Report($"读取梯形图文件 {Path.GetFileName(path)} 失败：{ex.Message}");
                continue;
            }
            program.Name = fileName;
            _programs.Add(program);
            Collections.Add(new LadderCollectionViewModel(program, savedName: fileName, onRenamed: Persist));
        }
        if (Collections.Count == 0)
        {
            var program = new LadderProgram { Name = "主程序" };
            _programs.Add(program);
            var item = new LadderCollectionViewModel(program, savedName: null, onRenamed: Persist);
            Collections.Add(item);
            Persist(item);
        }
        SelectedCollection = Collections.FirstOrDefault();
    }

    /// <summary>自动持久化单个集合到 Ladders\&lt;集合名&gt;.xml；重命名时先写新文件再删旧文件（文件名比较大小写不敏感，对齐 Windows 文件系统）。</summary>
    private void Persist(LadderCollectionViewModel item)
    {
        string? fileName = LadderStore.ToFileName(item.Name) ?? item.SavedName;
        if (fileName is null)
        {
            _reporter.Report("集合名为空，未自动保存到 Ladders 目录");
            return;
        }
        var conflict = Collections.FirstOrDefault(c => c != item
            && string.Equals(LadderStore.ToFileName(c.Name), fileName, StringComparison.OrdinalIgnoreCase));
        if (conflict is not null)
        {
            _reporter.Report($"集合「{conflict.Name}」与本集合共用文件 {fileName}.xml，内容将互相覆盖");
        }
        string? error = LadderStore.Save(fileName, LadderXml.Save(item.Model));
        if (error is not null)
        {
            _reporter.Report($"集合「{item.Name}」自动保存失败：{error}");
            return;
        }
        if (item.SavedName is { } old && !string.Equals(old, fileName, StringComparison.OrdinalIgnoreCase))
        {
            string? deleteError = LadderStore.Delete(old);
            if (deleteError is not null)
            {
                _reporter.Report($"集合「{item.Name}」重命名后旧文件 {old}.xml 删除失败，重启将出现重复集合：{deleteError}");
            }
        }
        item.SavedName = fileName;
    }

    /// <summary>当前打开集合的结构/内容变更后请求自动落盘（引擎故障自动停用不经此路径）。</summary>
    internal void RequestPersist()
    {
        if (SelectedCollection is { } item)
        {
            Persist(item);
        }
    }

    private bool CanEditStructure() => !IsEngineRunning;

    /// <summary>主窗口“启动”联动调用：随 TCP 服务同步启动扫描，全部集合参与；无梯级时静默跳过。</summary>
    public void StartWithServer()
    {
        int totalRungs = _programs.Sum(p => p.Rungs.Count);
        if (IsEngineRunning || totalRungs == 0)
        {
            return;
        }
        _engine.Start();
        IsEngineRunning = true;
        _reporter.Report($"梯形图引擎已启动（{Collections.Count} 个集合 / {totalRungs} 个梯级）");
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

    /// <summary>保存当前打开的集合为 XML 文件。</summary>
    [RelayCommand]
    private void SaveXml()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先选中要保存的梯形图集合");
            return;
        }
        string safeName = string.Join("_", SelectedCollection.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        string? path = _dialogs.PickSavePath(
            "XML 梯形图文件|*.xml",
            (safeName.Length > 0 ? safeName : "ladder") + ".xml",
            LadderStore.Folder);
        if (path is null)
        {
            return;
        }
        try
        {
            File.WriteAllText(path, LadderXml.Save(SelectedCollection.Model));
            _reporter.Report($"已保存集合「{SelectedCollection.Name}」的 {Rungs.Count} 个梯级到 {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _reporter.Report($"保存失败：{ex.Message}");
        }
    }

    /// <summary>载入 XML 文件替换当前打开集合的梯级。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void LoadXml()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先新建或选中一个梯形图集合");
            return;
        }
        string? path = _dialogs.PickOpenPath("XML 梯形图文件|*.xml", LadderStore.Folder);
        if (path is null)
        {
            return;
        }
        try
        {
            string xml = File.ReadAllText(path);
            (LadderProgram program, List<string> errors) = LadderXml.Parse(xml);
            if (program.Rungs.Count == 0 && errors.Count > 0)
            {
                _reporter.Report("载入失败，现有梯形图保持不变：\n" + string.Join("\n", errors));
                return;
            }
            LadderProgram current = SelectedCollection.Model;
            if (current.Rungs.Count > 0)
            {
                if (!_dialogs.Confirm(
                    $"当前集合「{current.Name}」已有 {current.Rungs.Count} 个梯级，载入将全部替换且不可撤销，是否继续？",
                    "载入 XML",
                    ConfirmKind.Warning))
                {
                    _reporter.Report("已取消载入，现有梯形图保持不变");
                    return;
                }
            }
            current.Rungs.Clear();
            current.Rungs.AddRange(program.Rungs);
            RebuildRungs();
            RequestPersist();
            _reporter.Report(errors.Count > 0
                ? $"已从 {path} 载入 {program.Rungs.Count} 个梯级到集合「{current.Name}」，{errors.Count} 个无效被跳过（第一条：{errors[0]}）"
                : $"已从 {path} 载入 {program.Rungs.Count} 个梯级到集合「{current.Name}」");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            _reporter.Report($"读取文件失败：{ex.Message}");
        }
    }

    /// <summary>单元格点击：打开编辑对话框并回写模型（引擎运行中禁止编辑）。</summary>
    public void RequestEdit(LadderCellViewModel cell)
    {
        if (IsEngineRunning)
        {
            _reporter.Report("梯形图引擎运行中，请先停止后再编辑");
            return;
        }
        var current = new LadderCellEditModel
        {
            IsOutput = cell.IsOutput,
            Kind = cell.Kind,
            Target = cell.Target,
            CmpOp = cell.CmpOp,
            CmpValue = cell.CmpValue,
            Operand = cell.Operand,
        };
        LadderCellEditModel? result = _dialogs.ShowLadderCellEdit(current);
        if (result is null)
        {
            return;
        }
        if (result.Clear)
        {
            cell.Kind = "";
            cell.Target = "";
            cell.Operand = "";
            cell.CmpOp = "ge";
            cell.CmpValue = 0;
        }
        else
        {
            cell.Kind = result.Kind;
            cell.Target = result.Target;
            cell.CmpOp = result.CmpOp;
            cell.CmpValue = result.CmpValue;
            cell.Operand = result.Operand;
        }
        ApplyRung(cell.Rung);
        RequestPersist();
    }

    /// <summary>把单元格 VM 状态写回核心模型（类型映射走 LadderKinds；对话框已校验，此处仅防御性兜底）。</summary>
    private void ApplyRung(LadderRungViewModel rung)
    {
        for (int s = 0; s < rung.Cells.Length; s++)
        {
            LadderCellViewModel cell = rung.Cells[s];
            if (!LadderKinds.TryParseContact(cell.Kind, out ContactKind kind) || kind == ContactKind.None)
            {
                rung.Model.Contacts[s] = null;
                continue;
            }
            if (kind == ContactKind.Inv)
            {
                rung.Model.Contacts[s] = new LadderContact(ContactKind.Inv, default);
                continue;
            }
            if (kind == ContactKind.Cmp)
            {
                if (LadderXml.TryParseOp(cell.CmpOp, out CmpOp op, out _)
                    && cell.CmpValue is >= 0 and <= 65535
                    && LadderXml.TryValidateWordTarget(cell.Target, out TargetRef wordTarget, out _))
                {
                    rung.Model.Contacts[s] = new LadderContact(ContactKind.Cmp, wordTarget, op, cell.CmpValue);
                }
                else
                {
                    rung.Model.Contacts[s] = null;
                }
                continue;
            }
            if (!LadderXml.TryValidateBitTarget(cell.Target, out TargetRef target, out _))
            {
                rung.Model.Contacts[s] = null;
                continue;
            }
            rung.Model.Contacts[s] = new LadderContact(kind, target);
        }
        if (!LadderKinds.TryParseCoil(rung.Output.Kind, out CoilKind coilKind) || coilKind == CoilKind.None)
        {
            rung.Model.Output = null;
            return;
        }
        if (coilKind.IsWordOp())
        {
            if (!LadderXml.TryValidateWordTarget(rung.Output.Target, out TargetRef wordTarget, out _))
            {
                rung.Model.Output = null;
                return;
            }
            if (rung.Output.Operand.Length > 0)
            {
                rung.Model.Output = LadderXml.TryValidateWordTarget(rung.Output.Operand, out TargetRef regOperand, out _)
                    ? new LadderCoil(coilKind, wordTarget, 0, regOperand)
                    : null;
                return;
            }
            rung.Model.Output = rung.Output.CmpValue is >= 0 and <= 65535
                ? new LadderCoil(coilKind, wordTarget, rung.Output.CmpValue)
                : null;
            return;
        }
        if (!LadderXml.TryValidateBitTarget(rung.Output.Target, out TargetRef bitTarget, out _))
        {
            rung.Model.Output = null;
            return;
        }
        rung.Model.Output = new LadderCoil(coilKind, bitTarget);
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
                rung.Cells[s].IsLit = scan?.SlotLit[s] ?? false;
            }
            rung.Output.IsLit = scan?.OutputLit ?? false;
        }
    }

    private void Renumber()
    {
        for (int i = 0; i < Rungs.Count; i++)
        {
            Rungs[i].Number = i + 1;
        }
    }
}
