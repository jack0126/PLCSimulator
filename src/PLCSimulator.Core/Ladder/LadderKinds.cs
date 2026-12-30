namespace PLCSimulator.Core.Ladder;

/// <summary>
/// 元件类型文本与枚举的统一映射：XML Type 属性与编辑器单元格 Kind 共用同一套记法（单一事实源）。
/// 枚举→文本一律显式穷举，新增成员漏配时抛异常而非静默降级（防止损坏工程文件 / 编辑回写篡改模型）；
/// 文本→枚举解析失败返回 false，由调用方决定报错文案。
/// </summary>
public static class LadderKinds
{
    // 触点类型文本
    /// <summary>空槽 / 无输出占位（XML 中保留布局用空串）。</summary>
    public const string None = "";
    /// <summary>常开触点。</summary>
    public const string No = "no";
    /// <summary>常闭触点。</summary>
    public const string Nc = "nc";
    /// <summary>上升沿触点。</summary>
    public const string Re = "re";
    /// <summary>下降沿触点。</summary>
    public const string Fe = "fe";
    /// <summary>比较触点（寄存器值与常量比较）。</summary>
    public const string Cmp = "cmp";
    /// <summary>取反触点（能流反转，无地址）。</summary>
    public const string Inv = "inv";
    /// <summary>逻辑或触点（上游能流与位地址逻辑或）；位或线圈（dest |= 操作数）共用同一文本。</summary>
    public const string Or = "or";

    // 线圈类型文本
    /// <summary>普通线圈输出。</summary>
    public const string Coil = "coil";
    /// <summary>置位线圈。</summary>
    public const string Set = "set";
    /// <summary>复位线圈。</summary>
    public const string Rst = "rst";
    /// <summary>赋值线圈（dest = 操作数）。</summary>
    public const string Mov = "mov";
    /// <summary>加法线圈（dest += 操作数）。</summary>
    public const string Add = "add";
    /// <summary>减法线圈（dest -= 操作数）。</summary>
    public const string Sub = "sub";
    /// <summary>乘法线圈（dest *= 操作数）。</summary>
    public const string Mul = "mul";
    /// <summary>除法线圈（dest /= 操作数，零操作数跳过）。</summary>
    public const string Div = "div";
    /// <summary>求余线圈（dest %= 操作数，零操作数跳过）。</summary>
    public const string Mod = "mod";
    /// <summary>位与线圈（dest &= 操作数）。</summary>
    public const string And = "and";
    /// <summary>位异或线圈（dest ^= 操作数）。</summary>
    public const string Xor = "xor";

    /// <summary>触点类型 → 文本（None → 空串占位，用于保留空槽布局）。</summary>
    public static string ContactText(ContactKind kind) => kind switch
    {
        ContactKind.None => None,
        ContactKind.No => No,
        ContactKind.Nc => Nc,
        ContactKind.Re => Re,
        ContactKind.Fe => Fe,
        ContactKind.Cmp => Cmp,
        ContactKind.Inv => Inv,
        ContactKind.Or => Or,
        _ => throw new InvalidOperationException($"未知触点类型：{kind}"),
    };

    /// <summary>文本 → 触点类型（Trim + 忽略大小写；""/none 解析为 None 空槽）。无效文本返回 false。</summary>
    public static bool TryParseContact(string? text, out ContactKind kind)
    {
        kind = text?.Trim().ToLowerInvariant() switch
        {
            "" or "none" => ContactKind.None,
            No => ContactKind.No,
            Nc => ContactKind.Nc,
            Re => ContactKind.Re,
            Fe => ContactKind.Fe,
            Cmp => ContactKind.Cmp,
            Inv => ContactKind.Inv,
            Or => ContactKind.Or,
            _ => (ContactKind)(-1),
        };
        return (int)kind != -1;
    }

    /// <summary>线圈类型 → 文本（None → 空串，表示无输出）。</summary>
    public static string CoilText(CoilKind kind) => kind switch
    {
        CoilKind.None => None,
        CoilKind.Coil => Coil,
        CoilKind.Set => Set,
        CoilKind.Reset => Rst,
        CoilKind.Mov => Mov,
        CoilKind.Add => Add,
        CoilKind.Sub => Sub,
        CoilKind.Mul => Mul,
        CoilKind.Div => Div,
        CoilKind.Mod => Mod,
        CoilKind.And => And,
        CoilKind.Or => Or,
        CoilKind.Xor => Xor,
        _ => throw new InvalidOperationException($"未知线圈类型：{kind}"),
    };

    /// <summary>文本 → 线圈类型（Trim + 忽略大小写；""/none 解析为 None）。无效文本返回 false。</summary>
    public static bool TryParseCoil(string? text, out CoilKind kind)
    {
        kind = text?.Trim().ToLowerInvariant() switch
        {
            "" or "none" => CoilKind.None,
            Coil => CoilKind.Coil,
            Set => CoilKind.Set,
            Rst => CoilKind.Reset,
            Mov => CoilKind.Mov,
            Add => CoilKind.Add,
            Sub => CoilKind.Sub,
            Mul => CoilKind.Mul,
            Div => CoilKind.Div,
            Mod => CoilKind.Mod,
            And => CoilKind.And,
            Or => CoilKind.Or,
            Xor => CoilKind.Xor,
            _ => (CoilKind)(-1),
        };
        return (int)kind != -1;
    }

    // 并联连线类型文本
    /// <summary>分支连线（左→右供电，同时向下传递能流）。</summary>
    public const string WireBranch = "branch";
    /// <summary>接入连线（从上取电给右，链到此为止）。</summary>
    public const string WireSink = "sink";
    /// <summary>接入并向下连线（从上取电给右，同时向下传递）。</summary>
    public const string WireSinkThru = "sinkthru";
    /// <summary>直通连线（竖线仅上下穿过本格，断开梯级左右串联路径）。</summary>
    public const string WireThru = "thru";

    /// <summary>连线类型 → 文本（None → 空串）。</summary>
    public static string WireText(WireKind kind) => kind switch
    {
        WireKind.None => None,
        WireKind.Branch => WireBranch,
        WireKind.Sink => WireSink,
        WireKind.SinkThru => WireSinkThru,
        WireKind.Thru => WireThru,
        _ => throw new InvalidOperationException($"未知连线类型：{kind}"),
    };

    /// <summary>文本 → 连线类型（Trim + 忽略大小写；""/none 解析为 None）。无效文本返回 false。</summary>
    public static bool TryParseWire(string? text, out WireKind kind)
    {
        kind = text?.Trim().ToLowerInvariant() switch
        {
            "" or "none" => WireKind.None,
            WireBranch => WireKind.Branch,
            WireSink => WireKind.Sink,
            WireSinkThru => WireKind.SinkThru,
            WireThru => WireKind.Thru,
            _ => (WireKind)(-1),
        };
        return (int)kind != -1;
    }
}
