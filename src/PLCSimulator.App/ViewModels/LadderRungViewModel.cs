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
                    ContactKind.Cmp => LadderXml.FormatWordAddress(c.Target),
                    _ => LadderXml.FormatBitAddress(c.Target),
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
            Output.Target = o.Kind.IsWordOp() ? LadderXml.FormatWordAddress(o.Target) : LadderXml.FormatBitAddress(o.Target);
            if (o.Kind.IsWordOp())
            {
                Output.Operand = o.RegisterOperand is { } reg ? LadderXml.FormatWordAddress(reg) : "";
                Output.CmpValue = o.ConstOperand;
            }
        }
    }

    /// <summary>核心层梯级模型（编辑回写的唯一事实源）。</summary>
    public LadderRung Model { get; }

    /// <summary>梯级序号（列表变动时刷新，从 1 起显示）。</summary>
    [ObservableProperty]
    private int _number;

    /// <summary>梯级启用状态：勾选回写模型并落盘；引擎故障自动停用只改模型，经 <see cref="RaiseEnabledChanged"/> 同步显示。</summary>
    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                // 引擎故障自动停用直接改模型不经此 setter，只有用户勾选才落盘
                _parent.RequestPersist();
            }
        }
    }

    /// <summary>触点槽单元格（从左到右，共 <see cref="LadderRung.ContactSlots"/> 个）。</summary>
    public LadderCellViewModel[] Cells { get; }

    /// <summary>线圈输出单元格（Slot=-1）。</summary>
    public LadderCellViewModel Output { get; }

    /// <summary>引擎侧自动停用（故障）时同步复选框显示。</summary>
    public void RaiseEnabledChanged() => OnPropertyChanged(nameof(Enabled));
}
