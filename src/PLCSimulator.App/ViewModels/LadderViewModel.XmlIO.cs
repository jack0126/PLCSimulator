using System.IO;
using System.Xml;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// <see cref="LadderViewModel"/> 的 XML 文件存取部分：当前集合另存为 / 从文件载入替换，
/// 附带对话框目录记忆（随 settings.json 持久化）。Ladders 目录内的集合持久化见 LadderViewModel.Collections.cs。
/// </summary>
public partial class LadderViewModel
{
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
}
