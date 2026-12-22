using CommunityToolkit.Mvvm.ComponentModel;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>一个梯级（表格编辑器的一行）。</summary>
public partial class LadderRungViewModel : ObservableObject
{
    private readonly LadderViewModel _parent;

    /// <summary>新建空梯级（模型全新，触点全空、默认启用）。</summary>
    public LadderRungViewModel(LadderViewModel parent)
    {
        _parent = parent;
        Model = new LadderRung();
        var cells = new List<LadderCellViewModel>(LadderRung.ContactSlots);
        for (int s = 0; s < LadderRung.ContactSlots; s++)
        {
            cells.Add(new LadderCellViewModel(parent, this, s));
        }
        Cells = [.. cells];
        Output = new LadderCellViewModel(parent, this, -1);
    }

    /// <summary>绑定既有模型并回填各单元格（枚举→文本统一走 <see cref="LadderKinds"/>）。</summary>
    public LadderRungViewModel(LadderViewModel parent, LadderRung model)
    {
        _parent = parent;
        Model = model;
        // 直接回填字段避免走 OnCommentChanged 触发落盘（初次绑定不是用户编辑）
        _comment = model.Comment;
        var cells = new List<LadderCellViewModel>(LadderRung.ContactSlots);
        for (int s = 0; s < LadderRung.ContactSlots; s++)
        {
            var cell = new LadderCellViewModel(parent, this, s);
            if (model.Contacts[s] is { } c && c.Kind != ContactKind.None)
            {
                // 枚举→文本映射收敛在 LadderKinds：新增类型漏配时显式报错而非静默显示为常开（编辑回写会损坏模型）
                cell.Kind = LadderKinds.ContactText(c.Kind);
                cell.Target = c.Kind switch
                {
                    ContactKind.Inv => "",
                    ContactKind.Cmp => c.Variable is { } cmpVar
                        ? LadderVariableName.ToRef(cmpVar)
                        : LadderXml.FormatWordAddress(c.Target!.Value),
                    _ => c.Variable is { } bitVar
                        ? LadderVariableName.ToRef(bitVar)
                        : c.Target is { } t ? LadderXml.FormatBitAddress(t) : "",
                };
                cell.CmpOp = LadderXml.OpToText(c.Op);
                cell.CmpValue = c.CompareValue;
            }
            cells.Add(cell);
        }
        Cells = [.. cells];
        Output = new LadderCellViewModel(parent, this, -1);
        if (model.Output is { } o && o.Kind != CoilKind.None)
        {
            Output.Kind = LadderKinds.CoilText(o.Kind);
            Output.Target = o.Variable is { } destVar
                ? LadderVariableName.ToRef(destVar)
                : o.Kind.IsWordOp()
                    ? LadderXml.FormatWordAddress(o.Target)
                    : LadderXml.FormatBitAddress(o.Target);
            if (o.Kind.IsWordOp())
            {
                Output.Operand = o.OperandVariable is { } opVar
                    ? LadderVariableName.ToRef(opVar)
                    : o.RegisterOperand is { } reg ? LadderXml.FormatWordAddress(reg) : "";
                Output.CmpValue = o.ConstOperand;
            }
        }
    }

    /// <summary>核心层梯级模型（编辑回写的唯一事实源）。</summary>
    public LadderRung Model { get; }

    /// <summary>梯级序号（列表变动时刷新，从 1 起显示）。</summary>
    [ObservableProperty]
    private int _number;

    /// <summary>梯级启用状态：勾选回写模型并标记未保存；引擎故障自动停用只改模型，经 <see cref="RaiseEnabledChanged"/> 同步显示。</summary>
    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                // 引擎故障自动停用直接改模型不经此 setter，只有用户勾选才标记未保存
                _parent.RequestPersist();
            }
        }
    }

    /// <summary>梯级说明：编辑回写模型并标记未保存（显示在梯级行右端，点击集合"保存"按钮后随 XML 持久化）。</summary>
    [ObservableProperty]
    private string _comment = "";

    partial void OnCommentChanged(string value)
    {
        if (Model.Comment == value)
        {
            return;
        }
        Model.Comment = value;
        _parent.RequestPersist();
    }

    /// <summary>触点槽单元格（从左到右，共 <see cref="LadderRung.ContactSlots"/> 个）。</summary>
    public LadderCellViewModel[] Cells { get; }

    /// <summary>线圈输出单元格（Slot=-1）。</summary>
    public LadderCellViewModel Output { get; }

    /// <summary>引擎侧自动停用（故障）时同步复选框显示。</summary>
    public void RaiseEnabledChanged() => OnPropertyChanged(nameof(Enabled));
}
