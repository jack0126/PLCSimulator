using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>变量定义区中的一行：包装核心 LadderVariable，名称/类型编辑回写模型并标记未保存。
/// 名称非法或与本集合其他变量重名时提示并回退（模型始终保持合法）。</summary>
public partial class LadderVariableViewModel : ObservableObject
{
    private readonly LadderViewModel _parent;

    /// <summary>变量类型下拉选项（Y / X / HR / IR）。</summary>
    public static LadderVarArea[] Areas { get; } = [LadderVarArea.Y, LadderVarArea.X, LadderVarArea.HR, LadderVarArea.IR];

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
