namespace PLCSimulator.App.ViewModels;

/// <summary>单元格编辑对话框的数据契约：Kind 为元件类型，Clear 表示清除该槽。</summary>
public sealed class LadderCellEditModel
{
    /// <summary>true 编辑线圈输出格；false 编辑触点槽。</summary>
    public bool IsOutput { get; init; }
    /// <summary>元件类型文本（LadderKinds 记法；空串=空槽）。</summary>
    public string Kind { get; set; } = "";
    /// <summary>目标地址文本（面板记法；inv 取反触点无地址）。</summary>
    public string Target { get; set; } = "";

    /// <summary>cmp 专用：eq/ne/gt/lt/ge/le。</summary>
    public string CmpOp { get; set; } = "ge";

    /// <summary>比较常量（cmp）或常量操作数（寄存器操作线圈），0~65535。</summary>
    public int CmpValue { get; set; }

    /// <summary>寄存器操作线圈（含赋值）：操作数寄存器地址文本（空则用 CmpValue 常量）。</summary>
    public string Operand { get; set; } = "";
    /// <summary>true 表示清除该槽（回写为 None）。</summary>
    public bool Clear { get; set; }
}
