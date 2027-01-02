using System.IO;
using System.Xml;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// <see cref="LadderViewModel"/> 的集合管理与持久化部分：
/// 集合新建/删除、启动载入与重新载入、单集合/批量保存（IsDirty 标记 → Ladders 目录落盘）、
/// 连通性校验的统一取消处理。
/// </summary>
public partial class LadderViewModel
{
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

    /// <summary>双击左侧集合列表项（或列表聚焦时按 F2）触发的重命名：弹出输入框（预填当前名），确认并校验后写回 Name——
    /// 经 onRenamed 标记未保存（列表项显示星号），点击"保存"按钮后才改名落盘；取消、空名不改，
    /// 新名与其他集合共用落盘文件名（含非法文件名字符归一后）或磁盘上已有同名文件时拒绝，避免保存时互相覆盖。</summary>
    [RelayCommand(CanExecute = nameof(CanEditStructure))]
    private void RenameCollection(LadderCollectionViewModel? item)
    {
        item ??= SelectedCollection;
        if (item is null)
        {
            _reporter.Report("请先选中要重命名的集合");
            return;
        }
        string? name = _dialogs.Prompt("重命名集合", "为集合输入新名称", item.Name);
        if (string.IsNullOrWhiteSpace(name) || name == item.Name)
        {
            return;
        }
        string? fileName = LadderStore.ToFileName(name);
        if (fileName is null)
        {
            _reporter.Report($"改名未生效：集合名「{name}」不含有效文件名字符，无法写入 Ladders 目录");
            return;
        }
        var conflict = Collections.FirstOrDefault(c => c != item
            && string.Equals(LadderStore.ToFileName(c.Name), fileName, StringComparison.OrdinalIgnoreCase));
        if (conflict is not null)
        {
            _reporter.Report($"改名未生效：已存在集合「{conflict.Name}」共用文件 {fileName}.xml，保存时会互相覆盖，请换一个名称");
            return;
        }
        if (!string.Equals(fileName, item.SavedName, StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(LadderStore.Folder, fileName + ".xml")))
        {
            _reporter.Report($"改名未生效：Ladders\\{fileName}.xml 已存在（可能对应启动时解析失败保留的集合），请换一个名称");
            return;
        }
        string old = item.Name;
        item.Name = name;
        _reporter.Report($"集合「{old}」已改名为「{name}」，点击「保存」后写入 XML");
    }

    /// <summary>重新载入：把当前选中集合从其已保存的文件（Ladders\&lt;已保存名&gt;.xml）重新读入，
    /// 丢弃全部未保存修改（含未保存的改名，集合名一并恢复为文件名）；引擎运行中或无未保存修改时不可用。</summary>
    [RelayCommand(CanExecute = nameof(CanReloadSelected))]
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

    /// <summary>撤消集合可用条件：与「保存集合」一致——非运行期且当前选中集合有未保存修改（无修改则无内容可撤消）。</summary>
    private bool CanReloadSelected() => CanEditStructure() && SelectedCollection?.IsDirty == true;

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
}
