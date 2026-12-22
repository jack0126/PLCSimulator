using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>梯级中的一个元件槽（触点或线圈）。Kind 记法与核心层统一映射见 <see cref="LadderKinds"/>。</summary>
public partial class LadderCellViewModel : ObservableObject
{
    private readonly LadderViewModel _parent;

    /// <summary>绑定父编辑器、所属梯级与槽序号（-1 为线圈输出槽），并创建编辑命令。</summary>
    public LadderCellViewModel(LadderViewModel parent, LadderRungViewModel rung, int slot)
    {
        _parent = parent;
        Rung = rung;
        Slot = slot;
        EditCommand = new RelayCommand(() => _parent.RequestEdit(this));
    }

    /// <summary>所属梯级视图模型。</summary>
    public LadderRungViewModel Rung { get; }

    /// <summary>触点槽序号 0~5；-1 表示线圈输出槽。</summary>
    public int Slot { get; }

    /// <summary>是否线圈输出槽（Slot < 0）。</summary>
    public bool IsOutput => Slot < 0;

    /// <summary>"" / no / nc / re / fe / cmp / inv / or（触点）或 "" / coil / set / rst / 运算（线圈）。</summary>
    [ObservableProperty]
    private string _kind = "";

    /// <summary>目标地址文本（面板记法；inv 无地址）。</summary>
    [ObservableProperty]
    private string _target = "";

    /// <summary>cmp 专用运算符与常量。</summary>
    [ObservableProperty]
    private string _cmpOp = "ge";

    /// <summary>比较常量（cmp）或常量操作数（寄存器操作线圈），0~65535。</summary>
    [ObservableProperty]
    private int _cmpValue;

    /// <summary>寄存器操作线圈（含赋值）：操作数寄存器地址（IR/HR），空串表示使用 CmpValue 常量。</summary>
    [ObservableProperty]
    private string _operand = "";

    /// <summary>最近一次扫描中该槽是否导通（仅引擎运行时更新）。</summary>
    [ObservableProperty]
    private bool _isLit;

    /// <summary>元件拖拽中是否悬停在本格上（仅空格作为合法落点时为 true，用于落点高亮）。</summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>打开本槽单元格编辑对话框（经父 VM 统一处理校验与回写）。</summary>
    public RelayCommand EditCommand { get; }

    /// <summary>是否空槽（无元件类型）。</summary>
    public bool IsEmpty => Kind.Length == 0;

    /// <summary>元件图形文本（梯形图符号，如 ─┤ ├─ / ──(S)──；空槽显示直通横线）。</summary>
    public string Glyph => Kind switch
    {
        LadderKinds.No when !IsOutput => "─┤ ├─",
        LadderKinds.Nc when !IsOutput => "─┤/├─",
        LadderKinds.Re => "─┤↑├─",
        LadderKinds.Fe => "─┤↓├─",
        LadderKinds.Cmp => $"─┤{Symbol}├─",
        LadderKinds.Inv => "─┤N├─",
        LadderKinds.Or => "─┤OR├─",
        LadderKinds.Coil => "──( )──",
        LadderKinds.Set => "──(S)──",
        LadderKinds.Rst => "──(R)──",
        LadderKinds.Mov => "──(=)──",
        LadderKinds.Add => "──(+)──",
        LadderKinds.Sub => "──(−)──",
        LadderKinds.Mul => "──(×)──",
        LadderKinds.Div => "──(÷)──",
        LadderKinds.Mod => "──(%)──",
        _ => IsOutput ? "──( )──" : "───────",
    };

    /// <summary>第二行文本：比较/运算元件显示"操作数 符号 值"，取反显示"取反"，其余显示地址。</summary>
    public string ValueText => Kind switch
    {
        LadderKinds.Cmp => $"{Target} {Symbol} {CmpValue}",
        LadderKinds.Inv => "能流取反",
        LadderKinds.Mov or LadderKinds.Add or LadderKinds.Sub or LadderKinds.Mul or LadderKinds.Div or LadderKinds.Mod
            => $"{Target} {ArithAssign} {OperandText}",
        _ => Target,
    };

    private string ArithAssign => Kind switch
    {
        LadderKinds.Mov => "=",
        LadderKinds.Add => "+=",
        LadderKinds.Sub => "-=",
        LadderKinds.Mul => "×=",
        LadderKinds.Div => "÷=",
        _ => "%=",
    };

    private string OperandText => Operand.Length > 0 ? Operand : CmpValue.ToString();

    private string Symbol => LadderXml.TryParseOp(CmpOp, out CmpOp op, out _)
        ? LadderXml.FormatOp(op)
        : "?";

    partial void OnKindChanged(string value)
    {
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ValueText));
    }

    partial void OnTargetChanged(string value) => OnPropertyChanged(nameof(ValueText));

    partial void OnCmpOpChanged(string value)
    {
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(ValueText));
    }

    partial void OnCmpValueChanged(int value) => OnPropertyChanged(nameof(ValueText));

    partial void OnOperandChanged(string value) => OnPropertyChanged(nameof(ValueText));
}
