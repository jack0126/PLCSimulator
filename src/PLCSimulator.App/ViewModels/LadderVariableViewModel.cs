using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>变量类型下拉选项：显示文本经 ToString 取 <see cref="Notation"/> 当前区前缀，
/// 选中值经 SelectedValuePath 回落到 <see cref="LadderVarArea"/>。</summary>
public sealed record AreaOption(LadderVarArea Value)
{
    public override string ToString() => LadderVariable.AreaText(Value);
}

/// <summary>变量定义区中的一行：包装核心 LadderVariable，名称/类型编辑回写模型并标记未保存。
/// 名称非法或与本集合其他变量重名时提示并回退（模型始终保持合法）。</summary>
public partial class LadderVariableViewModel : ObservableObject
{
    private readonly LadderViewModel _parent;

    private static readonly AreaOption[] s_areas = [new(LadderVarArea.Y), new(LadderVarArea.HR)];

    /// <summary>变量类型下拉选项（仅线圈 / 保持寄存器两区；显示名跟随面板记法前缀；旧文件中的其他区变量载入后显示为空，改选即迁移）。
    /// 经实例属性暴露：WPF 绑定路径无法解析静态属性，XAML 的 ItemsSource="{Binding Areas}" 只能绑到实例成员。</summary>
    public IReadOnlyList<AreaOption> Areas => s_areas;

    /// <summary>变量类型下拉 ToolTip（跟随当前区前缀）。</summary>
    public string AreaTypeTip => $"变量类型：{Notation.Output}=线圈 / {Notation.HoldingRegister}=保持寄存器";

    /// <summary>包装核心模型（引擎启动分配地址后回写 Model.Address）。</summary>
    public LadderVariableViewModel(LadderViewModel parent, LadderVariable model)
    {
        _parent = parent;
        Model = model;
        _name = model.Name;
        _description = model.Description;
        _selectedArea = model.Area;
    }

    /// <summary>核心层变量模型（引擎分配的唯一事实源）。</summary>
    public LadderVariable Model { get; }

    /// <summary>变量名（仅字母与数字，区分大小写，无需 $ 前缀；引用时写作 $名；失焦校验）。</summary>
    [ObservableProperty]
    private string _name;

    /// <summary>所属区 X / Y / IR / HR。</summary>
    [ObservableProperty]
    private LadderVarArea _selectedArea;

    /// <summary>变量说明（仅展示用途，直接回写模型并标记未保存）。</summary>
    [ObservableProperty]
    private string _description;

    partial void OnNameChanged(string value)
    {
        if (value == Model.Name)
        {
            return;
        }
        if (!LadderVariableName.TryNormalizeDeclaration(value, out string name))
        {
            _parent.Report($"变量名 \"{value}\" 无效：应以字母开头，仅允许字母与数字（区分大小写，无需 $ 前缀）");
            Name = Model.Name; // 回退（重入经相等判断短路）
            return;
        }
        if (_parent.IsVariableNameTaken(name, Model))
        {
            _parent.Report($"变量名 {name} 在当前集合中已存在");
            Name = Model.Name;
            return;
        }
        Model.Name = name;
        _parent.RequestPersist();
    }

    partial void OnDescriptionChanged(string value)
    {
        if (value == Model.Description)
        {
            return;
        }
        Model.Description = value;
        _parent.RequestPersist();
    }

    partial void OnSelectedAreaChanged(LadderVarArea value)
    {
        if (value == Model.Area)
        {
            return;
        }
        Model.Area = value;
        _parent.RequestPersist();
    }
}
