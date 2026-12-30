using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>下拉选项：键值 + 显示文本 + 图标资源键（几何定义在 Themes/LadderIcons.xaml，经 LadderIconConverter 解析）+ 符号内文字 + 是否在其上方显示分组分隔线。</summary>
public sealed record TypeOption(string Key, string Label, string Icon = "", string IconText = "", bool ShowSeparator = false);

/// <summary>梯形图单元格编辑对话框的视图模型：元件类型选择、字段显隐与地址/常量校验。</summary>
public partial class LadderCellEditViewModel : ObservableObject
{
    private const string ClearKey = "";
    private const string CmpKey = "cmp";
    private const string WireSrcKey = "wire-src";
    private const string WireThruKey = "wire-thru";
    private const string WireSinkKey = "wire-sink";
    private const string WireSinkThruKey = "wire-sinkthru";

    // 图标几何定义在 Themes/LadderIcons.xaml（XAML 资源），此处仅持有资源键
    private static readonly TypeOption[] ContactOptions =
    [
        new(ClearKey, "清除（空槽）", "LadderIcon.Clear"),
        new(WireSrcKey, "并联连线·分支", "LadderIcon.WireBranch", ShowSeparator: true),
        new(WireThruKey, "并联连线·直通", "LadderIcon.WireThru"),
        new(WireSinkThruKey, "并联连线·接入并向下", "LadderIcon.WireSinkThru"),
        new(WireSinkKey, "并联连线·接入", "LadderIcon.WireSink"),
        new("no", "常开触点", "LadderIcon.Bars"),
        new("nc", "常闭触点", "LadderIcon.Nc"),
        new("re", "上升沿", "LadderIcon.Re"),
        new("fe", "下降沿", "LadderIcon.Fe"),
        new("inv", "能流取反", "LadderIcon.TextBars", "N", ShowSeparator: true),
        new("or", "能流逻辑或", "LadderIcon.WideTextBars", "OR"),
        new(CmpKey, "比较元件", "LadderIcon.TextBars", "≥"),
    ];

    private static readonly TypeOption[] CoilOptions =
    [
        new(ClearKey, "清除（无输出）", "LadderIcon.Clear"),
        new("coil", "线圈", "LadderIcon.Coil", ShowSeparator: true),
        new("set", "置位线圈", "LadderIcon.Coil", "S"),
        new("rst", "复位线圈", "LadderIcon.Coil", "R"),
        new("mov", "赋值  dest = 操作数", "LadderIcon.Coil", "=", ShowSeparator: true),
        new("add", "加  dest += 操作数", "LadderIcon.Coil", "+"),
        new("sub", "减  dest -= 操作数", "LadderIcon.Coil", "−"),
        new("mul", "乘  dest ×= 操作数", "LadderIcon.Coil", "×"),
        new("div", "除  dest ÷= 操作数", "LadderIcon.Coil", "÷"),
        new("mod", "求余  dest %= 操作数", "LadderIcon.Coil", "%"),
        new("and", "位与  dest &= 操作数", "LadderIcon.Coil", "&", ShowSeparator: true),
        new("or", "位或  dest |= 操作数", "LadderIcon.Coil", "|"),
        new("xor", "位异或  dest ^= 操作数", "LadderIcon.Coil", "^"),
    ];

    // 注意："or" 同时是能流逻辑或触点（ContactOptions）的类型键，本表判定必须结合槽位（isOutput），
    // 仅输出槽算作寄存器操作线圈，触点槽的 "or" 走普通位触点路径
    private static readonly string[] ArithKeys = ["mov", "add", "sub", "mul", "div", "mod", "and", "or", "xor"];

    /// <summary>按槽位取元件类型选项集（编辑对话框与单元格右键快速菜单共用同一列表）。</summary>
    internal static IReadOnlyList<TypeOption> OptionsFor(bool isOutput) => isOutput ? CoilOptions : ContactOptions;

    /// <summary>该元件类型是否要求寄存器区（IR/HR）目标（cmp / 运算线圈）。
    /// 运算线圈键仅在输出槽成立（"or" 与逻辑或触点键重叠，须带槽位判定）。</summary>
    internal static bool NeedsWordTarget(string key, bool isOutput) => key == CmpKey || (isOutput && ArithKeys.Contains(key));

    /// <summary>该类型键是否为位线圈（coil/set/rst）：输出目标只允许线圈区 Y 与 Y 类型变量。</summary>
    internal static bool IsBitCoilKey(string key) => key is LadderKinds.Coil or LadderKinds.Set or LadderKinds.Rst;

    /// <summary>该类型键是否为寄存器操作线圈（算术/位运算/赋值）：输出目标只允许保持寄存器区 HR 与 HR 类型变量。
    /// 仅输出槽成立（"or" 与逻辑或触点键重叠，须带槽位判定）。</summary>
    internal static bool IsWordCoilKey(string key, bool isOutput) => isOutput && ArithKeys.Contains(key);

    /// <summary>是否并联连线类型键（wire-* 前缀，快速菜单与编辑对话框共用判定）。</summary>
    internal static bool IsWireKey(string? key) => key is not null && key.StartsWith("wire", StringComparison.Ordinal);

    /// <summary>连线类型键 → WireKind（键均来自本类固定选项表，调用前经 IsWireKey 过滤；
    /// 未知键说明选项与映射失同步，快速失败而非静默归类）。</summary>
    internal static WireKind WireKindFromKey(string key) => key switch
    {
        WireSrcKey => WireKind.Branch,
        WireSinkKey => WireKind.Sink,
        WireSinkThruKey => WireKind.SinkThru,
        WireThruKey => WireKind.Thru,
        _ => throw new InvalidOperationException($"未知并联连线类型键：{key}"),
    };

    /// <summary>连线格显示角色 → 类型键（角色均由 RoleFromWire 产出，未知角色同上快速失败）。</summary>
    internal static string WireKeyFromRole(string role) => role switch
    {
        LadderCellViewModel.RoleBranch => WireSrcKey,
        LadderCellViewModel.RoleSink => WireSinkKey,
        LadderCellViewModel.RoleSinkThru => WireSinkThruKey,
        LadderCellViewModel.RoleThru => WireThruKey,
        _ => throw new InvalidOperationException($"未知并联连线角色：{role}"),
    };

    private static readonly TypeOption[] OperatorOptionList =
    [
        new("eq", "=  等于"),
        new("ne", "<>  不等于"),
        new("gt", ">  大于"),
        new("lt", "<  小于"),
        new("ge", "≥  大于等于"),
        new("le", "≤  小于等于"),
    ];

    /// <summary>校验通过后触发；窗口收到后置 DialogResult=true 关闭。</summary>
    public event Action? RequestClose;

    /// <summary>以当前单元格内容初始化：域外值归一到合法选项，预填地址/常量/操作数字段。</summary>
    public LadderCellEditViewModel(LadderCellEditModel current)
    {
        IsOutput = current.IsOutput;
        // 域外值归一（等价旧版 `?? ClearKey` / `?? "ge"` 兜底）：不匹配选项时下拉绑定会回写 null，
        // 初值先归一到合法域，Confirm 读到的 SelectedKind/SelectedCmpOp 恒在选项集内
        TypeOption[] kindOptions = IsOutput ? CoilOptions : ContactOptions;
        _selectedKind = kindOptions.Any(o => o.Key == current.Kind) ? current.Kind : ClearKey;
        _selectedCmpOp = OperatorOptionList.Any(o => o.Key == current.CmpOp) ? current.CmpOp : "ge";
        _targetText = current.Target;
        _variables = current.Variables;
        Bits = new BinaryBitsViewModel((ushort)current.CmpValue, v => ValueText = v.ToString());
        _valueText = current.CmpValue.ToString();
        _operandText = current.Operand;
        SyncBits();
    }

    /// <summary>是否编辑线圈输出格（决定类型选项集与字段显隐）。</summary>
    public bool IsOutput { get; }

    /// <summary>常量输入的二进制位编辑行（与寄存器编辑对话框共用组件）。</summary>
    public BinaryBitsViewModel Bits { get; }

    /// <summary>当前集合声明的自定义变量（$引用查表校验；null 表示无可用声明）。</summary>
    private readonly IReadOnlyList<LadderVariable>? _variables;

    /// <summary>当前集合声明的自定义变量（地址建议菜单展示 $ 变量候选用；null 表示无可用声明）。</summary>
    public IReadOnlyList<LadderVariable>? Variables => _variables;

    /// <summary>校验通过后的编辑结果（对话框确认关闭后由调用方读取）。</summary>
    public LadderCellEditModel Result { get; private set; } = new();

    /// <summary>元件类型下拉（触点槽 / 线圈槽两套选项）。</summary>
    public IReadOnlyList<TypeOption> TypeOptions => IsOutput ? CoilOptions : ContactOptions;

    /// <summary>比较运算符下拉选项（eq/ne/gt/lt/ge/le）。</summary>
    public IReadOnlyList<TypeOption> OperatorOptions => OperatorOptionList;

    /// <summary>当前选中的元件类型键（LadderKinds 记法，空串=清除）。</summary>
    [ObservableProperty]
    private string _selectedKind;

    /// <summary>当前选中的比较运算符键（cmp 专用）。</summary>
    [ObservableProperty]
    private string _selectedCmpOp = "ge";

    /// <summary>地址输入文本（面板记法）。</summary>
    [ObservableProperty]
    private string _targetText = "";

    /// <summary>操作数寄存器地址文本（寄存器操作线圈专用，留空则用常量）。</summary>
    [ObservableProperty]
    private string _operandText = "";

    /// <summary>常量输入文本（十进制或 0x 十六进制）。</summary>
    [ObservableProperty]
    private string _valueText = "";

    /// <summary>校验错误文本（非空时禁用确认并显示提示）。</summary>
    [ObservableProperty]
    private string _errorText = "";

    /// <summary>选中键是否为寄存器操作线圈（结合槽位：触点槽的 "or" 是逻辑或触点，不算运算线圈）。</summary>
    private bool IsArith(string kind) => IsOutput && ArithKeys.Contains(kind);

    private bool IsClearKind => SelectedKind == ClearKey;

    private bool IsCmpKind => SelectedKind == CmpKey;

    private bool IsInvKind => SelectedKind == "inv";

    private bool IsArithKind => IsArith(SelectedKind);

    /// <summary>是否选中并联连线类型（分支/接入/接入并向下，均无地址字段）。</summary>
    private bool IsWireKind => IsWireKey(SelectedKind);

    partial void OnSelectedKindChanged(string value)
    {
        ErrorText = "";
        OnPropertyChanged(nameof(ShowAddress));
        OnPropertyChanged(nameof(ShowCmp));
        OnPropertyChanged(nameof(ShowArith));
        OnPropertyChanged(nameof(ShowValue));
        OnPropertyChanged(nameof(TargetLabelText));
        OnPropertyChanged(nameof(AddressTipText));
        OnPropertyChanged(nameof(HasAddressTip));
        OnPropertyChanged(nameof(ValueLabelText));
        SyncBits();
    }

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnTargetTextChanged(string value) => ErrorText = "";

    partial void OnValueTextChanged(string value)
    {
        ErrorText = "";
        SyncBits();
    }

    partial void OnOperandTextChanged(string value)
    {
        ErrorText = "";
    }

    /// <summary>位行同步：常量文本合法就一直显示（已填寄存器操作数时常量虽不参与结果，位行仍保留）。</summary>
    private void SyncBits()
    {
        if (U16Value.Parse(ValueText, out ushort num) == U16ParseResult.Ok)
        {
            Bits.SyncFrom(num);
        }
        else
        {
            Bits.Hide();
        }
    }

    // 显隐属性为 bool，XAML 端经 BooleanToVisibilityConverter 映射（VM 不依赖 WPF 类型）
    /// <summary>是否显示地址字段（空槽、inv 取反与并联连线无地址，隐藏）。</summary>
    public bool ShowAddress => !(IsClearKind || IsInvKind || IsWireKind);

    /// <summary>是否显示比较运算符下拉（仅 cmp）。</summary>
    public bool ShowCmp => IsCmpKind;

    /// <summary>是否显示操作数寄存器字段（仅寄存器操作线圈）。</summary>
    public bool ShowArith => IsArithKind;

    /// <summary>是否显示常量字段（cmp 比较常量 / 操作线圈常量操作数）。</summary>
    public bool ShowValue => IsCmpKind || IsArithKind;

    /// <summary>是否为边沿触点（上升沿/下降沿，地址可留空检测能流边沿）。</summary>
    private bool IsEdgeKind => SelectedKind is LadderKinds.Re or LadderKinds.Fe;

    /// <summary>比较元件操作数是寄存器区，地址提示语不同；位线圈输出只允许线圈区、寄存器操作线圈输出只允许保持寄存器区；
    /// 地址栏均支持 $变量名 引用集合变量；区前缀跟随 <see cref="Notation"/> 当前配置。</summary>
    public string TargetLabelText => IsCmpKind
        ? $"操作数地址（{Notation.InputRegister}00 / {Notation.HoldingRegister}00 或 $变量名）"
        : IsArithKind
            ? $"输出地址（仅 {Notation.HoldingRegister}00 或 {Notation.HoldingRegister} 类型 $变量名）"
            : IsOutput
                ? $"输出地址（仅 {Notation.Output}00 或 {Notation.Output} 类型 $变量名）"
                : IsEdgeKind
                    ? $"地址（{Notation.Input}00 / {Notation.Output}00 或 $变量名，可留空）"
                    : $"地址（{Notation.Input}00 / {Notation.Output}00 或 $变量名）";

    /// <summary>操作数寄存器字段提示语（区前缀跟随 <see cref="Notation"/> 当前配置）。</summary>
    public string OperandLabelText => $"操作数寄存器（可选，{Notation.InputRegister}00 / {Notation.HoldingRegister}00；留空用常量）";

    /// <summary>地址字段下方提示：仅边沿触点说明能流边沿用法；其余类型无提示。</summary>
    public string AddressTipText => IsEdgeKind
        ? "Tips：地址留空时检测上游能流的沿变化"
        : "";

    /// <summary>是否有地址提示（无提示时隐藏 Tip 行，避免留白）。</summary>
    public bool HasAddressTip => AddressTipText.Length > 0;

    /// <summary>常量字段提示语（cmp 为比较常量，操作线圈为常量操作数）。</summary>
    public string ValueLabelText => IsArithKind
        ? "操作数常量（操作数寄存器留空时生效，0~65535 或 0x 十六进制）"
        : "比较常量（0~65535 或 0x 十六进制）";

    /// <summary>是否存在校验错误（驱动错误提示条显隐）。</summary>
    public bool HasError => ErrorText.Length > 0;

    [RelayCommand]
    private void Confirm()
    {
        string kind = SelectedKind;
        string cmpOp = SelectedCmpOp;
        if (kind == ClearKey)
        {
            Result = new LadderCellEditModel { IsOutput = IsOutput, Clear = true };
            RequestClose?.Invoke();
            return;
        }
        if (kind == "inv")
        {
            Result = new LadderCellEditModel { IsOutput = IsOutput, Kind = "inv" };
            RequestClose?.Invoke();
            return;
        }
        if (IsWireKey(kind))
        {
            // 并联连线无地址/常量字段，无需此处校验；竖链合法性（接入型需上方同列向下供电）由启动/保存前的连通性校验统一拦截
            Result = new LadderCellEditModel { IsOutput = IsOutput, Kind = kind };
            RequestClose?.Invoke();
            return;
        }
        if (IsArith(kind))
        {
            if (!TryValidateTargetRef(TargetText, needWord: true, bitMustBeCoil: false, wordMustBeHr: true, out string dest, out string destError))
            {
                ErrorText = destError;
                return;
            }
            string operandText = OperandText.Trim();
            string operandFormatted = "";
            int cmpValue = 0;
            if (operandText.Length > 0)
            {
                if (!TryValidateTargetRef(operandText, needWord: true, out operandFormatted, out string operandError))
                {
                    ErrorText = operandError;
                    return;
                }
            }
            else if (!TryParseConstant(ValueText, "操作数常量", out cmpValue, out string valueError))
            {
                ErrorText = valueError;
                return;
            }
            Result = new LadderCellEditModel
            {
                IsOutput = IsOutput,
                Kind = kind,
                Target = dest,
                CmpOp = cmpOp,
                CmpValue = cmpValue,
                Operand = operandFormatted,
            };
            RequestClose?.Invoke();
            return;
        }
        if (IsCmpKind)
        {
            if (!LadderXml.TryParseOp(cmpOp, out _, out string opError))
            {
                ErrorText = opError;
                return;
            }
            if (!TryParseConstant(ValueText, "比较常量", out int cmpValue, out string valueError))
            {
                ErrorText = valueError;
                return;
            }
            if (!TryValidateTargetRef(TargetText, needWord: true, out string wordTarget, out string wordError))
            {
                ErrorText = wordError;
                return;
            }
            Result = new LadderCellEditModel
            {
                IsOutput = IsOutput,
                Kind = kind,
                Target = wordTarget,
                CmpOp = cmpOp,
                CmpValue = cmpValue,
            };
            RequestClose?.Invoke();
            return;
        }
        if (IsEdgeKind && TargetText.Trim().Length == 0)
        {
            // 边沿触点地址留空：检测本触点上游能流的边沿，无需位地址
            Result = new LadderCellEditModel { IsOutput = IsOutput, Kind = kind };
            RequestClose?.Invoke();
            return;
        }
        if (!TryValidateTargetRef(TargetText, needWord: false, bitMustBeCoil: IsOutput, out string target, out string error))
        {
            ErrorText = error;
            return;
        }
        Result = new LadderCellEditModel
        {
            IsOutput = IsOutput,
            Kind = kind,
            Target = target,
            CmpOp = cmpOp,
            CmpValue = 0,
        };
        RequestClose?.Invoke();
    }

    /// <summary>解析 0~65535 常量文本（判定复用 U16Value）；失败返回带字段名前缀的错误描述。</summary>
    private static bool TryParseConstant(string text, string field, out int value, out string error)
    {
        if (U16Value.Parse(text, out ushort u16) == U16ParseResult.Ok)
        {
            value = u16;
            error = "";
            return true;
        }
        value = 0;
        error = $"{field}无效：\"{text.Trim()}\"（应为 0~65535 整数或 0x 十六进制）";
        return false;
    }

    /// <summary>校验目标/操作数引用：$开头按当前集合变量声明查表（类型区须匹配 needWord/bitMustBeCoil），
    /// 否则按面板记法地址解析；成功时 formatted 返回规范化文本（$变量名原样保留，地址统一面板记法）。</summary>
    private bool TryValidateTargetRef(string text, bool needWord, out string formatted, out string error)
        => TryValidateTargetRef(text, needWord, bitMustBeCoil: false, wordMustBeHr: false, out formatted, out error);

    private bool TryValidateTargetRef(string text, bool needWord, bool bitMustBeCoil, out string formatted, out string error)
        => TryValidateTargetRef(text, needWord, bitMustBeCoil, wordMustBeHr: false, out formatted, out error);

    private bool TryValidateTargetRef(string text, bool needWord, bool bitMustBeCoil, bool wordMustBeHr, out string formatted, out string error)
    {
        var variableMap = _variables?.ToDictionary(v => v.Name, StringComparer.Ordinal);
        if (!LadderXml.TryValidateRef(text, needWord, variableMap, out string? variable, out TargetRef target, out error, bitMustBeCoil, wordMustBeHr))
        {
            formatted = "";
            return false;
        }
        formatted = variable is not null
            ? LadderVariableName.ToRef(variable) // 引用展示统一加 $ 前缀
            : needWord
                ? LadderXml.FormatWordAddress(target)
                : LadderXml.FormatBitAddress(target);
        error = "";
        return true;
    }
}
