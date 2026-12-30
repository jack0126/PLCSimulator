using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// <see cref="LadderViewModel"/> 的变量定义区部分：底部可收起的变量表
/// （随选中集合重建）、增删变量与引用计数提示、变量重名查询（供变量行 VM 编辑校验）。
/// </summary>
public partial class LadderViewModel
{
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
}
