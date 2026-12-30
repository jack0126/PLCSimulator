namespace PLCSimulator.Core.Data;

/// <summary>面板端口名全局配置：内部数据与解析恒以规范名 X / Y / IR / HR 为准，
/// 自定义端口名做成四个统一的静态属性（<see cref="Input"/> / <see cref="Output"/> /
/// <see cref="InputRegister"/> / <see cref="HoldingRegister"/>），从配置读出后在属性内部处理差异：
/// 无自定义名（空/非法/与规范名相同）返回原名，有自定义名返回自定义后的名字。
/// 面板、MCP、MQTT、OPC UA、EtherNet/IP、梯形图统一从这四个属性取端口名展示；
/// 地址解析恒接受规范名，自定义名作为等价别名（长前缀优先命中）。
/// 梯形图 XML 持久化恒用 <see cref="CanonicalInput"/> 等规范名，载入后再按当前端口名展示使用。</summary>
public static class Notation
{
    /// <summary>离散输入区规范默认前缀（内部固定记法，解析恒接受）。</summary>
    public const string CanonicalInput = "X";
    /// <summary>线圈区规范默认前缀。</summary>
    public const string CanonicalOutput = "Y";
    /// <summary>输入寄存器区规范默认前缀。</summary>
    public const string CanonicalInputRegister = "IR";
    /// <summary>保持寄存器区规范默认前缀。</summary>
    public const string CanonicalHoldingRegister = "HR";

    // null = 未自定义（属性返回规范名）；自定义与规范名的差异全部收敛在属性内部
    private static string? _inputCustom;
    private static string? _outputCustom;
    private static string? _inputRegisterCustom;
    private static string? _holdingRegisterCustom;

    /// <summary>任一端端口名实际变化后触发（UI 侧据此刷新记法相关文案）。</summary>
    public static event Action? Changed;

    /// <summary>离散输入（X 区）当前端口名：有自定义名返回自定义名，否则返回规范名 X；
    /// 赋值非法或与规范名相同时视为未自定义。</summary>
    public static string Input
    {
        get => _inputCustom ?? CanonicalInput;
        set => SetCustom(ref _inputCustom, value, CanonicalInput);
    }

    /// <summary>线圈（Y 区）当前端口名：有自定义名返回自定义名，否则返回规范名 Y。</summary>
    public static string Output
    {
        get => _outputCustom ?? CanonicalOutput;
        set => SetCustom(ref _outputCustom, value, CanonicalOutput);
    }

    /// <summary>输入寄存器（IR 区）当前端口名：有自定义名返回自定义名，否则返回规范名 IR。</summary>
    public static string InputRegister
    {
        get => _inputRegisterCustom ?? CanonicalInputRegister;
        set => SetCustom(ref _inputRegisterCustom, value, CanonicalInputRegister);
    }

    /// <summary>保持寄存器（HR 区）当前端口名：有自定义名返回自定义名，否则返回规范名 HR。</summary>
    public static string HoldingRegister
    {
        get => _holdingRegisterCustom ?? CanonicalHoldingRegister;
        set => SetCustom(ref _holdingRegisterCustom, value, CanonicalHoldingRegister);
    }

    private static void SetCustom(ref string? field, string? value, string canonical)
    {
        string normalized = Normalize(value, canonical);
        string? custom = normalized == canonical ? null : normalized;
        if (field == custom)
        {
            return;
        }
        field = custom;
        Changed?.Invoke();
    }

    /// <summary>按数据区取当前端口名（自定义名或规范名）。</summary>
    public static string For(DataArea area) => area switch
    {
        DataArea.DiscreteInput => Input,
        DataArea.Coil => Output,
        DataArea.InputRegister => InputRegister,
        _ => HoldingRegister,
    };

    /// <summary>按数据区取规范端口名（梯形图 XML 持久化专用，恒为 X/Y/IR/HR）。</summary>
    public static string CanonicalFor(DataArea area) => area switch
    {
        DataArea.DiscreteInput => CanonicalInput,
        DataArea.Coil => CanonicalOutput,
        DataArea.InputRegister => CanonicalInputRegister,
        _ => CanonicalHoldingRegister,
    };

    /// <summary>地址解析候选：当前端口名（自定义在前）+ 规范名兜底，
    /// 按前缀长度降序，保证长前缀优先命中（如自定义 I 与规范 IR 并存时 IR00 解析为输入寄存器）。</summary>
    public static IEnumerable<(string Prefix, DataArea Area)> Candidates()
    {
        var list = new List<(string, DataArea)>
        {
            (Input, DataArea.DiscreteInput),
            (Output, DataArea.Coil),
            (InputRegister, DataArea.InputRegister),
            (HoldingRegister, DataArea.HoldingRegister),
            (CanonicalInput, DataArea.DiscreteInput),
            (CanonicalOutput, DataArea.Coil),
            (CanonicalInputRegister, DataArea.InputRegister),
            (CanonicalHoldingRegister, DataArea.HoldingRegister),
        };
        return list
            .GroupBy(c => c.Item1, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(c => c.Item1.Length);
    }

    /// <summary>归一化端口名文本：Trim 并转大写，仅接受 1~4 位 ASCII 字母，非法回退 <paramref name="fallback"/>。</summary>
    public static string Normalize(string? text, string fallback)
    {
        text = text?.Trim().ToUpperInvariant() ?? "";
        if (text.Length is < 1 or > 4)
        {
            return fallback;
        }
        foreach (char ch in text)
        {
            if (!char.IsAsciiLetter(ch))
            {
                return fallback;
            }
        }
        return text;
    }
}
