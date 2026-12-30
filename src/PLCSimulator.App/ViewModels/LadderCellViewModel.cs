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
        PickKindCommand = new RelayCommand<string?>(key =>
        {
            if (key is not null)
            {
                _parent.RequestPickKind(this, key);
            }
        });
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

    // WireRole 显示角色取值常量（连线角色是梯级级模型状态的展示映射，"" 表示无连线）
    /// <summary>分支（左→右供电并向下传递）。</summary>
    public const string RoleBranch = "src";
    /// <summary>接入（从上取电给右，链到此为止）。</summary>
    public const string RoleSink = "sink";
    /// <summary>接入并向下。</summary>
    public const string RoleSinkThru = "both";
    /// <summary>直通（竖线仅上下穿过本格，左右不通）。</summary>
    public const string RoleThru = "thru";

    /// <summary>并联连线角色（由父 VM 按模型刷新）："" 无连线 / "src" 分支 / "sink" 接入 / "both" 接入并向下 / "thru" 直通。</summary>
    [ObservableProperty]
    private string _wireRole = "";

    /// <summary>模型连线类型 → 显示角色（None → ""）。</summary>
    public static string RoleFromWire(WireKind kind) => kind switch
    {
        WireKind.Branch => RoleBranch,
        WireKind.Sink => RoleSink,
        WireKind.SinkThru => RoleSinkThru,
        WireKind.Thru => RoleThru,
        _ => "",
    };

    /// <summary>元件拖拽中是否悬停在本格上（仅空格作为合法落点时为 true，用于落点高亮）。</summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>打开本槽单元格编辑对话框（经父 VM 统一处理校验与回写）。</summary>
    public RelayCommand EditCommand { get; }

    /// <summary>右键快速菜单选择元件类型（键为 LadderKinds 记法或 wire-* 连线键）。</summary>
    public RelayCommand<string?> PickKindCommand { get; }

    /// <summary>右键快速菜单选项（触点槽/线圈槽各自列表，与编辑对话框同源）。</summary>
    public IReadOnlyList<TypeOption> TypeOptions => LadderCellEditViewModel.OptionsFor(IsOutput);

    /// <summary>是否空槽（无元件且非连线格；连线格不可拖入元件）。</summary>
    public bool IsEmpty => Kind.Length == 0 && WireRole.Length == 0;

    /// <summary>是否为并联连线格（取能流或接入）。</summary>
    public bool IsWire => WireRole.Length > 0;

    /// <summary>元件图形文本（梯形图符号，如 ─┤ ├─ / ──(S)──；空槽显示直通横线；连线格显示竖线节点，
    /// 成员格左侧无横线——左母线到连线槽的通路已断开）。</summary>
    public string Glyph => WireRole switch
    {
        RoleBranch => "──┬──",
        RoleSinkThru => "  ┣──",
        RoleSink => "  ┗──",
        RoleThru => "  │  ",
        _ => Kind switch
        {
            LadderKinds.No when !IsOutput => "─┤ ├─",
            LadderKinds.Nc when !IsOutput => "─┤/├─",
            LadderKinds.Re => "─┤↑├─",
            LadderKinds.Fe => "─┤↓├─",
            LadderKinds.Cmp => $"─┤{Symbol}├─",
            LadderKinds.Inv => "─┤N├─",
            LadderKinds.Or when !IsOutput => "─┤OR├─",
            LadderKinds.Coil => "──( )──",
            LadderKinds.Set => "──(S)──",
            LadderKinds.Rst => "──(R)──",
            LadderKinds.Mov => "──(=)──",
            LadderKinds.Add => "──(+)──",
            LadderKinds.Sub => "──(−)──",
            LadderKinds.Mul => "──(×)──",
            LadderKinds.Div => "──(÷)──",
            LadderKinds.Mod => "──(%)──",
            LadderKinds.And => "──(&)──",
            LadderKinds.Or => "──(|)──",
            LadderKinds.Xor => "──(^)──",
            _ => IsOutput ? "──( )──" : "───────",
        },
    };

    /// <summary>第二行文本：比较/运算元件显示"操作数 符号 值"，取反显示"取反"，其余显示地址；连线格不加注释文字。</summary>
    public string ValueText => WireRole.Length > 0
        ? ""
        : Kind switch
        {
            LadderKinds.Cmp => $"{Target} {Symbol} {CmpValue}",
            LadderKinds.Inv => "能流取反",
            LadderKinds.Mov or LadderKinds.Add or LadderKinds.Sub or LadderKinds.Mul or LadderKinds.Div or LadderKinds.Mod
                or LadderKinds.And or LadderKinds.Xor
                or LadderKinds.Or when IsOutput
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
        LadderKinds.And => "&=",
        LadderKinds.Or => "|=",
        LadderKinds.Xor => "^=",
        LadderKinds.Mod => "%=",
        _ => throw new InvalidOperationException($"未知寄存器操作线圈类型：{Kind}"),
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

    partial void OnWireRoleChanged(string value)
    {
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsWire));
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
