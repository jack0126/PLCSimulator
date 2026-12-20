namespace PLCSimulator.Core.Data;

/// <summary>地址目标引用，仅接受面板记法 "X00"（离散输入）/ "Y00"（线圈）/
/// "IR00"（输入寄存器）/ "HR00"（保持寄存器）。</summary>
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

    /// <summary>解析面板记法地址（大小写不敏感，编号为纯十进制）；失败返回 false，不抛异常。</summary>
    public static bool TryParse(string? text, out TargetRef target)
    {
        target = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        text = text.Trim();
        // X/Y 记法：X=离散输入（1x）、Y=线圈（0x），编号为十进制
        if (text.Length > 1 && (text[0] is 'X' or 'x' or 'Y' or 'y')
            && TryParseNumber(text[1..], out int xyAddress))
        {
            target = new TargetRef(
                char.ToUpperInvariant(text[0]) == 'X' ? DataArea.DiscreteInput : DataArea.Coil,
                xyAddress);
            return true;
        }
        // IR/HR 记法：输入寄存器（3x）/ 保持寄存器（4x），编号为十进制
        if (text.Length > 2
            && TryParseNumber(text[2..], out int wordAddress)
            && (text.StartsWith("IR", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("HR", StringComparison.OrdinalIgnoreCase)))
        {
            target = new TargetRef(
                char.ToUpperInvariant(text[0]) == 'I' ? DataArea.InputRegister : DataArea.HoldingRegister,
                wordAddress);
            return true;
        }
        return false;
    }

    /// <summary>是否位区目标（线圈 / 离散输入）。</summary>
    public bool IsBitArea => Area is DataArea.Coil or DataArea.DiscreteInput;

    /// <summary>回写面板记法（两位零填充，如 X00 / HR12）。</summary>
    public override string ToString()
    {
        string prefix = Area switch
        {
            DataArea.Coil => "Y",
            DataArea.DiscreteInput => "X",
            DataArea.InputRegister => "IR",
            _ => "HR",
        };
        return $"{prefix}{Address:D2}";
    }
}
