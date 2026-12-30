using System.Collections.ObjectModel;
using System.IO;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

    /// <summary>拖拽调序命令参数（From→To 均为当前集合内索引）。</summary>
    public sealed record RungMove(int From, int To);

    /// <summary>元件拖拽移动命令参数：源格内容平移到目标格（目标格必须为空，不交换）。</summary>
    public sealed record CellMove(LadderCellViewModel Source, LadderCellViewModel Target);

/// <summary>
/// 梯形图视图模型：维护具名集合列表（新建/删除/重命名/切换打开），表格化编辑当前集合的梯级，
/// 启停扫描引擎（所有集合同时参与扫描）、XML 文件存取、导通状态回显。
/// 集合编辑/重命名只标记未保存（IsDirty），由列表项出现的"保存"按钮手动持久化到
/// %AppData%\PLCSimulator\Ladders\&lt;集合名&gt;.xml（启动时自动载入）。
/// 扫描随主窗口"启动/停止"联动；引擎运行期间锁定结构与集合编辑（运行中锁定地址）。
/// 单元格/梯级/集合的 VM 类型见同目录 LadderCellViewModel / LadderRungViewModel / LadderCollectionViewModel。
/// </summary>
public partial class LadderViewModel : ObservableObject
{
    private readonly LadderEngine _engine;
    private readonly List<LadderProgram> _programs;
    private readonly IStatusReporter _reporter;
    private readonly IDialogService _dialogs;
    private readonly Action? _saveSettings;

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

    /// <summary>当前选中集合的变量定义区（切换集合时重建）。</summary>
    public ObservableCollection<LadderVariableViewModel> Variables { get; } = new();

    /// <summary>变量定义区当前选中的变量行（删除目标）。</summary>
    [ObservableProperty]
    private LadderVariableViewModel? _selectedVariable;

    /// <summary>底部变量定义区是否展开（可上下收缩，默认收起）。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddVariableCommand))]
    private bool _isVariablesOpen = false;

    /// <summary>收起/展开按钮图标（Segoe MDL2：展开态向下、收起态向上，与日志区收起/展开按钮一致）。</summary>
    public string VariablesToggleGlyph => IsVariablesOpen ? "\uE70D" : "\uE70E";

    partial void OnIsVariablesOpenChanged(bool value) => OnPropertyChanged(nameof(VariablesToggleGlyph));

    [RelayCommand]
    private void ToggleVariables() => IsVariablesOpen = !IsVariablesOpen;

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

    /// <summary>创建扫描引擎与共享集合列表，并订阅梯级故障自动停用提示。
    /// saveSettings：目录记忆等轻量设置的持久化回调（选择 XML 文件后触发）。</summary>
    public LadderViewModel(PlcDataStore store, IStatusReporter reporter, IDialogService dialogs, Action? saveSettings = null)
    {
        _programs = [];
        _engine = new LadderEngine(store, _programs);
        _reporter = reporter;
        _dialogs = dialogs;
        _saveSettings = saveSettings;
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

    partial void OnSelectedCollectionChanged(LadderCollectionViewModel? value)
    {
        RebuildRungs();
        RebuildVariables();
    }

    /// <summary>把当前选中集合的变量声明加载进变量定义区。</summary>
    private void RebuildVariables()
    {
        Variables.Clear();
        SelectedVariable = null;
        if (SelectedCollection is null)
        {
            return;
        }
        foreach (var variable in SelectedCollection.Model.Variables)
        {
            Variables.Add(new LadderVariableViewModel(this, variable));
        }
    }

    /// <summary>变量名是否已被当前集合的其他变量占用（名称区分大小写）。</summary>
    internal bool IsVariableNameTaken(string name, LadderVariable self)
        => SelectedCollection is { } collection && collection.Model.Variables.Any(v => v != self && v.Name == name);

    /// <summary>状态栏文本输出（变量行 VM 编辑校验提示共用）。</summary>
    internal void Report(string message) => _reporter.Report(message);

    [RelayCommand(CanExecute = nameof(CanAddVariable))]
    private void AddVariable()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先新建或选中一个梯形图集合");
            return;
        }
        // 从 Var1 起取首个未占用的默认名（声明名不含 $ 前缀）
        int n = 1;
        while (SelectedCollection.Model.Variables.Any(v => v.Name == $"Var{n}"))
        {
            n++;
        }
        var model = new LadderVariable { Name = $"Var{n}", Area = LadderVarArea.Y };
        SelectedCollection.Model.Variables.Add(model);
        var item = new LadderVariableViewModel(this, model);
        Variables.Add(item);
        SelectedVariable = item;
        RequestPersist();
    }

    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void DeleteVariable(LadderVariableViewModel? item)
    {
        if (item is null || SelectedCollection is null)
        {
            return;
        }
        int refCount = CountVariableRefRungs(item.Name);
        string message = refCount > 0
            ? $"变量「{item.Name}」被 {refCount} 个梯级引用，删除后这些梯级的引用将无法解析（引擎下次启动时自动停用）。确定删除吗？"
            : $"确定删除变量「{item.Name}」吗？";
        if (!_dialogs.Confirm(message, "删除变量", ConfirmKind.Question))
        {
            return;
        }
        SelectedCollection.Model.Variables.Remove(item.Model);
        Variables.Remove(item);
        if (SelectedVariable == item)
        {
            SelectedVariable = null;
        }
        RequestPersist();
    }

    /// <summary>统计当前集合中引用指定变量的梯级数（触点 Variable / 线圈 Variable / 线圈 OperandVariable，
    /// 与引擎一致容忍残留的 $ 前缀写法）。删除变量前调用，用于确认框提示悬空引用后果。</summary>
    private int CountVariableRefRungs(string name)
    {
        if (SelectedCollection is not { } collection)
        {
            return 0;
        }
        static bool RefsVariable(string? reference, string name)
            => reference is not null && (reference.StartsWith('$') ? reference[1..] : reference) == name;
        int count = 0;
        foreach (LadderRung rung in collection.Model.Rungs)
        {
            bool referenced = rung.Contacts.Any(c => c is { } contact && RefsVariable(contact.Variable, name))
                || (rung.Output is { } output
                    && (RefsVariable(output.Variable, name) || RefsVariable(output.OperandVariable, name)));
            if (referenced)
            {
                count++;
            }
        }
        return count;
    }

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
        RefreshWires();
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
        var item = new LadderCollectionViewModel(program, savedName: null, onRenamed: MarkDirty);
        Collections.Add(item);
        SelectedCollection = item;
        item.IsDirty = true;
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
        RefreshWires();
        RequestPersist();
    }

    /// <summary>拖拽过程中调序命令：只移动编辑表格与核心模型（序号保持不变），编号与落盘延迟到结束命令统一处理。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void MoveRung(RungMove move)
    {
        var (from, to) = move;
        if (from == to || from < 0 || to < 0 || from >= Rungs.Count || to >= Rungs.Count
            || SelectedCollection is null)
        {
            return;
        }
        var rung = Rungs[from];
        Rungs.Move(from, to);
        SelectedCollection.Model.Rungs.RemoveAt(from);
        SelectedCollection.Model.Rungs.Insert(to, rung.Model);
        SelectedRung = rung;
        RefreshWires();
    }

    /// <summary>拖拽结束命令：统一重排梯级编号并落盘。</summary>
    [RelayCommand]
    private void FinishRungReorder()
    {
        Renumber();
        RequestPersist();
    }

    /// <summary>拖拽移动元件：源格内容平移到空目标格（原格清空，不与已有元件交换），回写两行模型并标记未保存；
    /// 源为并联连线格时改走 <see cref="MoveWire"/>（连线格 Kind 为空，平移 Kind 无效）。
    /// 编辑过程不做连通性检查，违规路线由“启动/保存”前校验统一拦截。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void MoveCell(CellMove move)
    {
        var (src, dst) = move;
        if (src is null || dst is null || ReferenceEquals(src, dst)
            || src.IsOutput || dst.IsOutput || !dst.IsEmpty)
        {
            return;
        }
        if (src.IsWire)
        {
            MoveWire(src, dst);
            return;
        }
        dst.Kind = src.Kind;
        dst.Target = src.Target;
        dst.CmpOp = src.CmpOp;
        dst.CmpValue = src.CmpValue;
        dst.Operand = src.Operand;
        src.Kind = "";
        src.Target = "";
        src.Operand = "";
        src.CmpOp = "ge";
        src.CmpValue = 0;
        ApplyRung(src.Rung);
        ApplyRung(dst.Rung);
        RequestPersist();
    }

    /// <summary>拖拽移动并联连线格：把源列的连线形态平移到空目标格（源列清除）。
    /// 编辑过程不做连通性检查（竖链断开、落入断开区等由“启动/保存”前校验统一拦截）。</summary>
    private void MoveWire(LadderCellViewModel src, LadderCellViewModel dst)
    {
        WireKind kind = src.Rung.Model.Wires[src.Slot];
        src.Rung.Model.Wires[src.Slot] = WireKind.None;
        dst.Rung.Model.Wires[dst.Slot] = kind;
        ApplyRung(src.Rung);
        ApplyRung(dst.Rung);
        RefreshWires();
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
        RefreshWires();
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
            Collections.Add(new LadderCollectionViewModel(program, savedName: fileName, onRenamed: MarkDirty));
        }
        if (Collections.Count == 0)
        {
            var program = new LadderProgram { Name = "主程序" };
            _programs.Add(program);
            var item = new LadderCollectionViewModel(program, savedName: null, onRenamed: MarkDirty);
            Collections.Add(item);
            Persist(item);
        }
        SelectedCollection = Collections.FirstOrDefault();
    }

    /// <summary>重新载入：把当前选中集合从其已保存的文件（Ladders\&lt;已保存名&gt;.xml）重新读入，
    /// 丢弃全部未保存修改（含未保存的改名，集合名一并恢复为文件名）；引擎运行中不可用。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void Reload()
    {
        if (SelectedCollection is not { } item)
        {
            _reporter.Report("请先选中要重新载入的梯形图集合");
            return;
        }
        if (item.SavedName is not { } fileName)
        {
            _reporter.Report($"集合「{item.Name}」尚未保存到文件，无法重新载入");
            return;
        }
        if (item.IsDirty
            && !_dialogs.Confirm(
                $"集合「{item.Name}」有未保存的修改，重新载入将丢弃这些修改并恢复为文件 {fileName}.xml 的内容，是否继续？",
                "重新载入",
                ConfirmKind.Warning))
        {
            _reporter.Report("已取消重新载入，现有梯形图保持不变");
            return;
        }
        string path = Path.Combine(LadderStore.Folder, fileName + ".xml");
        LadderProgram program;
        try
        {
            (program, List<string> errors) = LadderXml.Parse(File.ReadAllText(path));
            if (program.Rungs.Count == 0 && errors.Count > 0)
            {
                _reporter.Report("重新载入失败，现有梯形图保持不变：\n" + string.Join("\n", errors));
                return;
            }
            if (errors.Count > 0)
            {
                _reporter.Report($"梯形图文件 {fileName}.xml 有 {errors.Count} 个问题（第一条：{errors[0]}）");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            _reporter.Report($"读取文件 {path} 失败：{ex.Message}");
            return;
        }
        // 原地替换模型内容，保持引擎持有的 LadderProgram 引用有效（与载入 XML 同策略）
        LadderProgram current = item.Model;
        current.Rungs.Clear();
        current.Rungs.AddRange(program.Rungs);
        current.Variables.Clear();
        current.Variables.AddRange(program.Variables);
        // 改名会经 OnNameChanged 触发 MarkDirty，故须先赋值再复位未保存标记
        item.Name = fileName;
        RebuildRungs();
        RebuildVariables();
        item.IsDirty = false;
        _reporter.Report($"已从 {path} 重新载入集合「{item.Name}」（{current.Rungs.Count} 个梯级 / {current.Variables.Count} 个变量）");
    }

    /// <summary>连通性校验失败的统一取消处理：弹窗逐条列出原因并报告取消摘要，返回是否已取消。
    /// 保存/导出/启动预检各入口共用，保证提示格式一致。</summary>
    private bool AlertConnectivityCancelled(string subject, string action, IReadOnlyList<string> errors)
    {
        if (errors.Count == 0)
        {
            return false;
        }
        string message = $"{subject}存在连不通的路线，已取消{action}";
        _dialogs.Alert(message + "：\n" + string.Join("\n", errors), action, ConfirmKind.Warning);
        _reporter.Report(message);
        return true;
    }

    /// <summary>持久化单个集合到 Ladders\&lt;集合名&gt;.xml（点击"保存"按钮时调用）；保存前先做连通性校验，
    /// 存在连不通的路线即取消保存并弹窗列出原因；重命名时先写新文件再删旧文件（文件名比较大小写不敏感，
    /// 对齐 Windows 文件系统）。返回是否保存成功。</summary>
    private bool Persist(LadderCollectionViewModel item)
    {
        if (AlertConnectivityCancelled($"集合「{item.Name}」", "保存", LadderConnectivity.Validate(item.Model)))
        {
            return false;
        }
        string? fileName = LadderStore.ToFileName(item.Name) ?? item.SavedName;
        if (fileName is null)
        {
            _reporter.Report("集合名为空，未保存到 Ladders 目录");
            return false;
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
            _reporter.Report($"集合「{item.Name}」保存失败：{error}");
            return false;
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
        return true;
    }

    /// <summary>当前打开集合的结构/内容变更后标记未保存：列表项出现"保存"按钮，点击后经 <see cref="Persist"/> 落盘（引擎故障自动停用不经此路径）。</summary>
    internal void RequestPersist()
    {
        if (SelectedCollection is { } item)
        {
            item.IsDirty = true;
        }
    }

    /// <summary>改名同步回调：只标记未保存，等待用户点击"保存"按钮。</summary>
    private void MarkDirty(LadderCollectionViewModel item) => item.IsDirty = true;

    /// <summary>保存按钮命令：落盘命令指定（或当前选中）的集合并复位未保存标记；失败时保持标记等待重试。</summary>
    [RelayCommand]
    private void SaveCollection(LadderCollectionViewModel? item)
    {
        item ??= SelectedCollection;
        if (item is null)
        {
            _reporter.Report("请先选中要保存的集合");
            return;
        }
        if (Persist(item))
        {
            item.IsDirty = false;
            _reporter.Report($"已保存集合「{item.Name}」的 {item.Model.Rungs.Count} 个梯级到 Ladders\\{item.SavedName}.xml");
        }
    }

    /// <summary>是否存在未保存修改的集合（主窗口关闭前检查）。</summary>
    public bool HasUnsavedChanges => Collections.Any(c => c.IsDirty);

    /// <summary>保存全部有未保存修改的集合并复位标记，返回是否全部成功（任一失败时该集合保持标记，主窗口取消关闭等待重试）。</summary>
    public bool SaveAllDirty()
    {
        bool allSaved = true;
        foreach (var item in Collections.Where(c => c.IsDirty).ToList())
        {
            if (Persist(item))
            {
                item.IsDirty = false;
            }
            else
            {
                allSaved = false;
            }
        }
        return allSaved;
    }

    private bool CanEditStructure() => !IsEngineRunning;

    /// <summary>添加变量要求：非运行期且底部变量定义区处于展开状态。</summary>
    private bool CanAddVariable() => CanEditStructure() && IsVariablesOpen;

    /// <summary>主窗口“启动”前连通性预检：存在连不通的路线时统一弹窗并报告取消，返回是否已取消。</summary>
    public bool PrecheckConnectivity()
        => AlertConnectivityCancelled("梯形图", "启动", ValidateConnectivity());

    /// <summary>全部集合的连通性校验：返回连不通的路线描述列表，空 = 通过。</summary>
    private List<string> ValidateConnectivity()
    {
        var errors = new List<string>();
        foreach (LadderProgram program in _programs)
        {
            errors.AddRange(LadderConnectivity.Validate(program));
        }
        return errors;
    }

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

    /// <summary>保存/载入 XML 对话框上次使用的目录（随 settings.json 持久化）；null 表示未记录。</summary>
    public string? LastXmlDir { get; set; }

    /// <summary>XML 对话框初始目录：优先上次使用且仍存在的目录，否则回退"文档"目录（不再默认 AppData 集合存储目录）。</summary>
    private string ResolveXmlDialogDir()
        => LastXmlDir is not null && Directory.Exists(LastXmlDir)
            ? LastXmlDir
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>用户在对话框选定文件后记录其所在目录并持久化，下次保存/载入从该目录开始。</summary>
    private void RememberXmlDialogDir(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is null || dir == LastXmlDir)
        {
            return;
        }
        LastXmlDir = dir;
        _saveSettings?.Invoke();
    }

    /// <summary>保存当前打开的集合为 XML 文件；保存前先做连通性校验，存在连不通的路线即取消保存并弹窗列出原因。</summary>
    [RelayCommand]
    private void SaveXml()
    {
        if (SelectedCollection is null)
        {
            _reporter.Report("请先选中要保存的梯形图集合");
            return;
        }
        if (AlertConnectivityCancelled($"集合「{SelectedCollection.Name}」", "保存 XML", LadderConnectivity.Validate(SelectedCollection.Model)))
        {
            return;
        }
        string safeName = string.Join("_", SelectedCollection.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        string? path = _dialogs.PickSavePath(
            "XML 梯形图文件|*.xml",
            (safeName.Length > 0 ? safeName : "ladder") + ".xml",
            ResolveXmlDialogDir());
        if (path is null)
        {
            return;
        }
        RememberXmlDialogDir(path);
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
        string? path = _dialogs.PickOpenPath("XML 梯形图文件|*.xml", ResolveXmlDialogDir());
        if (path is null)
        {
            return;
        }
        RememberXmlDialogDir(path);
        try
        {
            string xml = File.ReadAllText(path);
            (LadderProgram program, List<string> errors) = LadderXml.Parse(xml);
            if (program.Rungs.Count == 0 && errors.Count > 0)
            {
                _reporter.Report("载入失败，现有梯形图保持不变：\n" + string.Join("\n", errors));
                return;
            }
            // XML 根元素带集合名且列表中已存在同名集合（不含当前载入目标）时取消载入，避免改名后产生重名集合
            if (!string.IsNullOrWhiteSpace(program.Name)
                && Collections.Any(c => !ReferenceEquals(c, SelectedCollection)
                    && string.Equals(c.Name, program.Name, StringComparison.OrdinalIgnoreCase)))
            {
                _dialogs.Alert(
                    $"集合列表中已存在与 XML 集合名「{program.Name}」重名的集合，载入已取消，现有梯形图保持不变。",
                    "载入 XML",
                    ConfirmKind.Warning);
                _reporter.Report($"载入取消：集合列表中已存在与 XML 集合名「{program.Name}」重名的集合，现有梯形图保持不变");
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
            // XML 根元素带 Name 时同步集合名称（Name 变更会经 OnNameChanged 同步模型并触发含文件改名的持久化）
            if (!string.IsNullOrWhiteSpace(program.Name) && program.Name != current.Name)
            {
                SelectedCollection!.Name = program.Name;
            }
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

    /// <summary>单元格双击：打开编辑对话框并回写模型（引擎运行中禁止编辑）。
    /// 放置不做连通性检查，断开区等违规布局由“启动/保存”前校验统一拦截。</summary>
    public void RequestEdit(LadderCellViewModel cell) => RequestEdit(cell, null);

    /// <summary>打开编辑对话框；presetKind 非空时预选该元件类型（右键快速菜单需补地址时跳转使用）。</summary>
    public void RequestEdit(LadderCellViewModel cell, string? presetKind)
    {
        if (IsEngineRunning)
        {
            _reporter.Report("梯形图引擎运行中，请先停止后再编辑");
            return;
        }
        // 连线格打开时预选对应连线选项（连线角色是梯级级状态，不占 Kind）
        string currentKind = cell.IsWire ? LadderCellEditViewModel.WireKeyFromRole(cell.WireRole) : cell.Kind;
        var current = new LadderCellEditModel
        {
            IsOutput = cell.IsOutput,
            Kind = presetKind ?? currentKind,
            Target = cell.Target,
            CmpOp = cell.CmpOp,
            CmpValue = cell.CmpValue,
            Operand = cell.Operand,
            Variables = SelectedCollection?.Model.Variables,
        };
        LadderCellEditModel? result = _dialogs.ShowLadderCellEdit(current);
        if (result is null)
        {
            return;
        }
        if (LadderCellEditViewModel.IsWireKey(result.Kind))
        {
            ApplyWire(cell, result.Kind);
            return;
        }
        if (result.Clear)
        {
            ApplyQuickKind(cell, "");
            return;
        }
        RemoveWireColumn(cell);
        cell.Kind = result.Kind;
        cell.Target = result.Target;
        cell.CmpOp = result.CmpOp;
        cell.CmpValue = result.CmpValue;
        cell.Operand = result.Operand;
        ApplyRung(cell.Rung);
        RefreshWires();
        RequestPersist();
    }

    /// <summary>右键快速菜单直接选择元件类型：清除/取反/连线即时生效；需要地址的类型
    /// 若当前目标对新类型仍合法则直接切换（如常开→常闭保留地址），否则打开已预选该类型的编辑对话框补地址
    /// （摘除本列连线推迟到确认变更后执行，取消对话框不改变任何数据）。</summary>
    public void RequestPickKind(LadderCellViewModel cell, string key)
    {
        if (IsEngineRunning)
        {
            _reporter.Report("梯形图引擎运行中，请先停止后再编辑");
            return;
        }
        if (LadderCellEditViewModel.IsWireKey(key))
        {
            ApplyWire(cell, key);
            return;
        }
        if (key.Length == 0 || key == "inv")
        {
            ApplyQuickKind(cell, key);
            return;
        }
        var variableMap = SelectedCollection is { } collection
            ? collection.Model.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal)
            : null;
        bool needWord = LadderCellEditViewModel.NeedsWordTarget(key, cell.IsOutput);
        // 位线圈（coil/set/rst）目标只允许 Y 区、寄存器操作线圈（mov/add/…）目标只允许 HR 区；
        // 原地址对新类型不再合法时改走对话框补地址
        bool bitMustBeCoil = LadderCellEditViewModel.IsBitCoilKey(key);
        bool wordMustBeHr = LadderCellEditViewModel.IsWordCoilKey(key, cell.IsOutput);
        // 边沿触点地址可留空（能流边沿）；其余类型地址须对新类型有效才能免对话框直接切换
        bool direct = cell.Target.Length == 0
            ? key is "re" or "fe"
            : LadderXml.TryValidateRef(cell.Target, needWord, variableMap, out _, out _, out _, bitMustBeCoil, wordMustBeHr)
                && (cell.Operand.Length == 0
                    || LadderXml.TryValidateRef(cell.Operand, true, variableMap, out _, out _, out _));
        if (!direct)
        {
            RequestEdit(cell, presetKind: key);
            return;
        }
        ApplyQuickKind(cell, key);
    }

    /// <summary>快速菜单即时变更的统一落库流程：摘除本列连线、回写单元格类型并持久化。
    /// 清除（空键）清空全部字段；取反仅清地址；其余类型保留现有目标（调用前已确认对新类型合法）。</summary>
    private void ApplyQuickKind(LadderCellViewModel cell, string kind)
    {
        RemoveWireColumn(cell);
        cell.Kind = kind;
        if (kind.Length == 0 || kind == "inv")
        {
            cell.Target = "";
        }
        if (kind.Length == 0)
        {
            cell.Operand = "";
            cell.CmpOp = "ge";
            cell.CmpValue = 0;
        }
        ApplyRung(cell.Rung);
        RefreshWires();
        RequestPersist();
    }

    /// <summary>连线列改选普通元件或清除：摘除本列连线并提示（其他列连线不受影响；
    /// 下方同列接入梯级的竖链断开由“启动/保存”前连通性校验兜底；线圈槽 Slot=-1 无连线）。</summary>
    private void RemoveWireColumn(LadderCellViewModel cell)
    {
        if (cell.Slot >= 0 && cell.Rung.Model.Wires[cell.Slot] != WireKind.None)
        {
            cell.Rung.Model.Wires[cell.Slot] = WireKind.None;
            _reporter.Report($"第 {cell.Slot + 1} 列连线已移除（下方同列接入线启动/保存时将检查连通性）");
        }
    }

    /// <summary>设置本梯级指定列的并联连线（分支/接入/接入并向下/直通）：该列清空为空格。
    /// 编辑过程不做连通性检查——接入列左侧断开区的元件/连线、上方无供电的竖链等由“启动/保存”前校验统一拦截。
    /// 同一梯级可多列并存（如某列接入、另一列再分支向下）。</summary>
    private void ApplyWire(LadderCellViewModel cell, string key)
    {
        WireKind kind = LadderCellEditViewModel.WireKindFromKey(key);
        LadderRungViewModel rung = cell.Rung;
        int slot = cell.Slot;
        rung.Model.Wires[slot] = kind;
        rung.Model.Contacts[slot] = null;
        cell.Kind = "";
        cell.Target = "";
        cell.CmpOp = "ge";
        cell.CmpValue = 0;
        cell.Operand = "";
        RefreshWires();
        RequestPersist();
    }

    /// <summary>按模型重算全部连线格的显示角色（分支/接入/接入并向下），结构与连线变动后调用。</summary>
    private void RefreshWires()
    {
        for (int i = 0; i < Rungs.Count; i++)
        {
            LadderRungViewModel rung = Rungs[i];
            for (int s = 0; s < rung.Cells.Length; s++)
            {
                string role = LadderCellViewModel.RoleFromWire(rung.Model.Wires[s]);
                LadderCellViewModel cell = rung.Cells[s];
                if (cell.WireRole != role)
                {
                    cell.WireRole = role;
                }
            }
        }
    }

    /// <summary>把单元格 VM 状态写回核心模型（类型映射走 LadderKinds；对话框已校验，此处仅防御性兜底）。
    /// 目标/操作数支持 $变量名：按当前集合变量声明查表校验，模型中记 Variable 字段，真实地址由引擎启动时分配回写。</summary>
    private void ApplyRung(LadderRungViewModel rung)
    {
        var variableMap = SelectedCollection is { } collection
            ? collection.Model.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal)
            : null;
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
                rung.Model.Contacts[s] = new LadderContact(ContactKind.Inv, null);
                continue;
            }
            if (kind == ContactKind.Cmp)
            {
                if (LadderXml.TryParseOp(cell.CmpOp, out CmpOp op, out _)
                    && cell.CmpValue is >= 0 and <= 65535
                    && LadderXml.TryValidateRef(cell.Target, needWord: true, variableMap,
                        out string? cmpVariable, out TargetRef wordTarget, out _))
                {
                    rung.Model.Contacts[s] = cmpVariable is not null
                        ? new LadderContact(ContactKind.Cmp, null, op, cell.CmpValue, cmpVariable)
                        : new LadderContact(ContactKind.Cmp, wordTarget, op, cell.CmpValue);
                }
                else
                {
                    rung.Model.Contacts[s] = null;
                }
                continue;
            }
            if (kind is ContactKind.Re or ContactKind.Fe && cell.Target.Trim().Length == 0)
            {
                // 边沿触点地址留空：按能流边沿求值，无需位地址
                rung.Model.Contacts[s] = new LadderContact(kind, null);
                continue;
            }
            if (!LadderXml.TryValidateRef(cell.Target, needWord: false, variableMap,
                    out string? variable, out TargetRef target, out _))
            {
                rung.Model.Contacts[s] = null;
                continue;
            }
            rung.Model.Contacts[s] = variable is not null
                ? new LadderContact(kind, null, Variable: variable)
                : new LadderContact(kind, target);
        }
        if (!LadderKinds.TryParseCoil(rung.Output.Kind, out CoilKind coilKind) || coilKind == CoilKind.None)
        {
            rung.Model.Output = null;
            return;
        }
        if (coilKind.IsWordOp())
        {
            if (!LadderXml.TryValidateRef(rung.Output.Target, needWord: true, variableMap,
                    out string? destVariable, out TargetRef wordTarget, out _, wordMustBeHr: true))
            {
                rung.Model.Output = null;
                return;
            }
            if (rung.Output.Operand.Length > 0)
            {
                if (!LadderXml.TryValidateRef(rung.Output.Operand, needWord: true, variableMap,
                        out string? operandVariable, out TargetRef regOperand, out _))
                {
                    rung.Model.Output = null;
                    return;
                }
                rung.Model.Output = operandVariable is not null
                    ? new LadderCoil(coilKind, wordTarget, 0, null, destVariable, operandVariable)
                    : new LadderCoil(coilKind, wordTarget, 0, regOperand, destVariable);
                return;
            }
            rung.Model.Output = rung.Output.CmpValue is >= 0 and <= 65535
                ? new LadderCoil(coilKind, wordTarget, rung.Output.CmpValue, null, destVariable)
                : null;
            return;
        }
        if (!LadderXml.TryValidateRef(rung.Output.Target, needWord: false, variableMap,
                out string? bitVariable, out TargetRef bitTarget, out _, bitMustBeCoil: true))
        {
            rung.Model.Output = null;
            return;
        }
        rung.Model.Output = bitVariable is not null
            ? new LadderCoil(coilKind, default, 0, null, bitVariable)
            : new LadderCoil(coilKind, bitTarget);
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

    private void Renumber()
    {
        for (int i = 0; i < Rungs.Count; i++)
        {
            Rungs[i].Number = i + 1;
        }
    }
}
