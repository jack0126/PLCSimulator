using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>下拉选项：键值 + 显示文本。</summary>
public sealed record TypeOption(string Key, string Label);

/// <summary>梯形图单元格编辑对话框的视图模型：元件类型选择、字段显隐与地址/常量校验。</summary>
public partial class LadderCellEditViewModel : ObservableObject
{
    private const string ClearKey = "";
    private const string CmpKey = "cmp";

    private static readonly TypeOption[] ContactOptions =
    [
        new(ClearKey, "— 清除（空槽） —"),
        new("no", "常开触点  ─┤ ├─"),
        new("nc", "常闭触点  ─┤/├─"),
        new("re", "上升沿  ─┤↑├─"),
        new("fe", "下降沿  ─┤↓├─"),
        new("inv", "能流取反  ─┤N├─"),
        new("or", "能流逻辑或  ─┤OR├─"),
        new(CmpKey, "比较元件  ─┤≥├─"),
    ];

    private static readonly TypeOption[] CoilOptions =
    [
        new(ClearKey, "— 清除（无输出） —"),
        new("coil", "线圈  ──( )──"),
        new("set", "置位线圈  ──(S)──"),
        new("rst", "复位线圈  ──(R)──"),
        new("mov", "赋值  dest = 操作数  ──(=)──"),
        new("add", "加  dest += 操作数  ──(+)──"),
        new("sub", "减  dest -= 操作数  ──(−)──"),
        new("mul", "乘  dest ×= 操作数  ──(×)──"),
        new("div", "除  dest ÷= 操作数  ──(÷)──"),
        new("mod", "求余  dest %= 操作数  ──(%)──"),
    ];

    private static readonly string[] ArithKeys = ["mov", "add", "sub", "mul", "div", "mod"];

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

    private static bool IsArith(string kind) => ArithKeys.Contains(kind);

    private bool IsClearKind => SelectedKind == ClearKey;

    private bool IsCmpKind => SelectedKind == CmpKey;

    private bool IsInvKind => SelectedKind == "inv";

    private bool IsArithKind => IsArith(SelectedKind);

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
    /// <summary>是否显示地址字段（空槽与 inv 取反无地址，隐藏）。</summary>
    public bool ShowAddress => !(IsClearKind || IsInvKind);

    /// <summary>是否显示比较运算符下拉（仅 cmp）。</summary>
    public bool ShowCmp => IsCmpKind;

    /// <summary>是否显示操作数寄存器字段（仅寄存器操作线圈）。</summary>
    public bool ShowArith => IsArithKind;

    /// <summary>是否显示常量字段（cmp 比较常量 / 操作线圈常量操作数）。</summary>
    public bool ShowValue => IsCmpKind || IsArithKind;

    /// <summary>是否为边沿触点（上升沿/下降沿，地址可留空检测能流边沿）。</summary>
    private bool IsEdgeKind => SelectedKind is LadderKinds.Re or LadderKinds.Fe;

    /// <summary>比较/运算元件操作数是寄存器区，地址提示语不同；地址栏均支持 $变量名 引用集合变量。</summary>
    public string TargetLabelText => IsCmpKind
        ? "操作数地址（IR00 / HR00 或 $变量名）"
        : IsArithKind
            ? "目标地址（IR00 / HR00 或 $变量名）"
            : IsEdgeKind
                ? "地址（X00 / Y00 或 $变量名，可留空）"
                : "地址（X00 / Y00 或 $变量名）";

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
        if (IsArith(kind))
        {
            if (!TryValidateTargetRef(TargetText, needWord: true, out string dest, out string destError))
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
        if (!TryValidateTargetRef(TargetText, needWord: false, out string target, out string error))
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

    /// <summary>校验目标/操作数引用：$开头按当前集合变量声明查表（类型区须匹配 needWord），否则按面板记法地址解析；
    /// 成功时 formatted 返回规范化文本（$变量名原样保留，地址统一面板记法）。</summary>
    private bool TryValidateTargetRef(string text, bool needWord, out string formatted, out string error)
    {
        var variableMap = _variables?.ToDictionary(v => v.Name, StringComparer.Ordinal);
        if (!LadderXml.TryValidateRef(text, needWord, variableMap, out string? variable, out TargetRef target, out error))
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
