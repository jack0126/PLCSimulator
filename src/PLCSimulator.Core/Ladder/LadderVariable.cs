using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>自定义变量所属区：X=离散输入（1x）/ Y=线圈（0x）/ IR=输入寄存器（3x）/ HR=保持寄存器（4x）。</summary>
public enum LadderVarArea
{
    X = 0,
    Y = 1,
    IR = 2,
    HR = 3,
}

/// <summary>
/// 自定义变量：梯形图集合声明后供本集合触点/线圈以 $名 引用。
/// 地址不随声明固定——引擎启动时按集合列表顺序（跨集合全局）与声明顺序，
/// 对每个区独立从 0xF000 起依次分配真实地址，0xF000~0xFFFF 为变量保留段。
/// </summary>
public sealed class LadderVariable
{
    /// <summary>变量名（不含 $ 前缀；仅字母与数字，区分大小写；引用时写作 $名 便于识别）。</summary>
    public string Name { get; set; } = "";

    /// <summary>变量说明（仅 UI 展示，不参与引擎逻辑）。</summary>
    public string Description { get; set; } = "";

    /// <summary>所属数据区（决定读写 X / Y / IR / HR 哪一个区）。</summary>
    public LadderVarArea Area { get; set; }

    /// <summary>启动时分配的真实地址（0xF000 起）；未启动分配时为 0 表示尚未分配。</summary>
    public int Address { get; set; }

    /// <summary>映射到数据区（X=离散输入 / Y=线圈 / IR=输入寄存器 / HR=保持寄存器）。</summary>
    public DataArea ToDataArea() => Area switch
    {
        LadderVarArea.X => DataArea.DiscreteInput,
        LadderVarArea.Y => DataArea.Coil,
        LadderVarArea.IR => DataArea.InputRegister,
        _ => DataArea.HoldingRegister,
    };

    /// <summary>是否寄存器区（IR/HR）；否则为位区（X/Y）。</summary>
    public bool IsWordArea => Area is LadderVarArea.IR or LadderVarArea.HR;

    /// <summary>类型显示文本（取 <see cref="Notation"/> 当前配置的区前缀）。</summary>
    public static string AreaText(LadderVarArea area) => area switch
    {
        LadderVarArea.X => Notation.Input,
        LadderVarArea.Y => Notation.Output,
        LadderVarArea.IR => Notation.InputRegister,
        _ => Notation.HoldingRegister,
    };

    /// <summary>类型持久化文本（恒为规范名 X / Y / IR / HR，XML 写盘专用，不随面板记法改名变化）。</summary>
    public static string CanonicalAreaText(LadderVarArea area) => area switch
    {
        LadderVarArea.X => Notation.CanonicalInput,
        LadderVarArea.Y => Notation.CanonicalOutput,
        LadderVarArea.IR => Notation.CanonicalInputRegister,
        _ => Notation.CanonicalHoldingRegister,
    };

    /// <summary>解析类型文本（梯形图文件恒以规范名 X / Y / IR / HR 持久化，此处仅接受规范名，
    /// 大小写不敏感；载入后显示经 <see cref="AreaText"/> 转换为当前自定义前缀）；失败返回 false。</summary>
    public static bool TryParseArea(string? text, out LadderVarArea area)
    {
        area = text?.Trim().ToUpperInvariant() switch
        {
            Notation.CanonicalInput => LadderVarArea.X,
            Notation.CanonicalOutput => LadderVarArea.Y,
            Notation.CanonicalInputRegister => LadderVarArea.IR,
            Notation.CanonicalHoldingRegister => LadderVarArea.HR,
            _ => (LadderVarArea)(-1),
        };
        return (int)area != -1;
    }
}

/// <summary>变量名与保留地址段的统一校验规则（引擎分配、UI 编辑、XML 解析共用）。
/// 声明名不含 $ 前缀（仅字母与数字）；引用一律写作 $名 以便识别。</summary>
public static class LadderVariableName
{
    /// <summary>变量保留段起始地址（含）。</summary>
    public const int BaseAddress = 0xF000;

    /// <summary>变量保留段结束地址（含）。</summary>
    public const int SegmentEnd = 0xFFFF;

    /// <summary>校验引用名：必须以 $ 开头、$ 后为合法变量名（字母开头，仅字母与数字，区分大小写）；成功返回 $名。</summary>
    public static bool TryNormalize(string? text, out string name)
    {
        name = text?.Trim() ?? "";
        if (name.Length < 2 || name[0] != '$' || !IsValidBareName(name[1..]))
        {
            name = "";
            return false;
        }
        return true;
    }

    /// <summary>校验声明名：字母开头、仅字母与数字、至少一个字符（区分大小写；容忍误输入的 $ 前缀并剥离）；成功返回不含 $ 的裸名。</summary>
    public static bool TryNormalizeDeclaration(string? text, out string name)
    {
        name = text?.Trim() ?? "";
        if (name.StartsWith('$'))
        {
            name = name[1..];
        }
        if (name.Length == 0 || !IsValidBareName(name))
        {
            name = "";
            return false;
        }
        return true;
    }

    /// <summary>声明名 → 引用名（加 $ 前缀，用于触点/线圈目标展示与 XML 写入）。</summary>
    public static string ToRef(string bareName) => "$" + bareName;

    /// <summary>裸名规则：字母开头，其余仅 ASCII 字母与数字（区分大小写）。</summary>
    private static bool IsValidBareName(string text)
    {
        if (text.Length == 0 || !char.IsAsciiLetter(text[0]))
        {
            return false;
        }
        foreach (char ch in text[1..])
        {
            if (!char.IsAsciiLetter(ch) && !char.IsAsciiDigit(ch))
            {
                return false;
            }
        }
        return true;
    }
}
