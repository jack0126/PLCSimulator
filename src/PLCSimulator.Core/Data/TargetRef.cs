namespace PLCSimulator.Core.Data;

/// <summary>地址目标引用，接受面板记法（默认 "X00" 离散输入 / "Y00" 线圈 / "IR00" 输入寄存器 / "HR00" 保持寄存器）。
/// 规范名 X/Y/IR/HR 恒可解析；<see cref="Notation"/> 配置的自定义端口名作为等价别名一并接受
/// （同名冲突时自定义名优先、长前缀优先命中）。</summary>
public readonly record struct TargetRef(DataArea Area, int Address)
{
    /// <summary>地址编号只接受纯十进制数字（不允许空白、正负号、千分位）。</summary>
    private static bool TryParseNumber(string text, out int value)
    {
        value = 0;
        if (text.Length is 0 or > 9)
        {
            return false;
        }
        foreach (char ch in text)
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }
        return int.TryParse(text, out value);
    }

    /// <summary>解析面板记法地址（面板/梯形图编辑输入；大小写不敏感，编号为纯十进制）：
    /// 规范名 X/Y/IR/HR 恒可用，自定义端口名等价；失败返回 false，不抛异常。</summary>
    public static bool TryParse(string? text, out TargetRef target) => TryParse(text, Notation.Candidates(), out target);

    /// <summary>按给定前缀候选解析面板记法（对外通道用 <c>CommPointAreas.Candidates</c>
    /// 的启动快照名：仅接受快照端口名，无规范名兜底）；大小写不敏感，编号为纯十进制。</summary>
    public static bool TryParse(string? text, IEnumerable<(string Prefix, DataArea Area)> candidates, out TargetRef target)
    {
        target = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        text = text.Trim();
        // 候选已按长度降序，长前缀先命中避免 I/IR 类歧义
        foreach ((string prefix, DataArea area) in candidates)
        {
            if (text.Length > prefix.Length
                && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && TryParseNumber(text[prefix.Length..], out int address))
            {
                target = new TargetRef(area, address);
                return true;
            }
        }
        return false;
    }

    /// <summary>是否位区目标（线圈 / 离散输入）。</summary>
    public bool IsBitArea => Area is DataArea.Coil or DataArea.DiscreteInput;

    /// <summary>回写面板记法（两位零填充，前缀取 <see cref="Notation"/> 当前配置，如 X00 / HR12）。</summary>
    public override string ToString() => $"{Notation.For(Area)}{Address:D2}";
}
