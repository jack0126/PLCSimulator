using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>触点类型：常开 / 常闭 / 比较（寄存器值与常量比较）/ 取反（能流反转，无地址）/
/// 逻辑或（能流与位地址逻辑或）/ 上升沿、下降沿（位信号跳变时仅一个扫描周期导通）。</summary>
public enum ContactKind
{
    None = 0,
    No = 1,
    Nc = 2,
    Cmp = 3,
    Inv = 4,
    Re = 5,
    Fe = 6,
    Or = 7,
}

/// <summary>比较运算符（无符号 16 位比较）。</summary>
public enum CmpOp
{
    Eq = 0,
    Ne = 1,
    Gt = 2,
    Lt = 3,
    Ge = 4,
    Le = 5,
}

/// <summary>线圈类型：普通输出 / 置位 / 复位 / 加 / 减 / 乘 / 除 / 求余 / 赋值。</summary>
public enum CoilKind
{
    None = 0,
    Coil = 1,
    Set = 2,
    Reset = 3,
    Add = 4,
    Sub = 5,
    Mul = 6,
    Div = 7,
    Mod = 8,
    Mov = 9,
}

/// <summary>线圈谓词。</summary>
public static class LadderOps
{
    /// <summary>是否为寄存器操作线圈（运算 dest op= 操作数 或 赋值 dest = 操作数，目标均为寄存器区）。</summary>
    public static bool IsWordOp(this CoilKind kind) =>
        kind is CoilKind.Mov or CoilKind.Add or CoilKind.Sub or CoilKind.Mul or CoilKind.Div or CoilKind.Mod;
}

/// <summary>触点：no/nc/or 目标为位区（X/Y），cmp 目标为寄存器区（ir/hr）并与 CompareValue 按 Op 比较，
/// re/fe 目标可空——为 null 时检测本触点上游能流的边沿而非位信号。
/// Variable 非 null 时表示目标为 $变量名（引擎启动时按声明回写 Target 为真实地址）。</summary>
public readonly record struct LadderContact(
    ContactKind Kind,
    TargetRef? Target,
    CmpOp Op = CmpOp.Eq,
    int CompareValue = 0,
    string? Variable = null);

/// <summary>线圈：coil/set/rst 目标为位区（X/Y）；寄存器操作线圈（运算/赋值）目标为寄存器区（IR/HR），
/// 操作数取 RegisterOperand（寄存器）或 ConstOperand（常量，RegisterOperand 为 null 时）。
/// Variable/OperandVariable 非 null 时表示目标/操作数为 $变量名（引擎启动时回写真实地址）。</summary>
public readonly record struct LadderCoil(
    CoilKind Kind,
    TargetRef Target,
    int ConstOperand = 0,
    TargetRef? RegisterOperand = null,
    string? Variable = null,
    string? OperandVariable = null);

/// <summary>
/// 一个梯级（rung）：固定数量串联触点槽 + 一个线圈输出。
/// 表格化编辑器的"行"即一个梯级；空槽视为直通。
/// </summary>
public sealed class LadderRung
{
    /// <summary>每梯级固定触点槽数量（编辑器列数，XML 布局按此保留空槽）。</summary>
    public const int ContactSlots = 6;

    /// <summary>梯级是否启用：停用后扫描跳过、输出不再驱动，边沿记忆在下个周期重建基线。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>串联触点（按从左到右顺序求值）；null 表示空槽直通。</summary>
    public LadderContact?[] Contacts { get; } = new LadderContact?[ContactSlots];

    /// <summary>梯级右端线圈；null 表示无输出（仅评估，不写值）。</summary>
    public LadderCoil? Output { get; set; }

    /// <summary>梯级说明文字（仅展示用，不参与扫描；随 XML 持久化，空串表示未填写）。</summary>
    public string Comment { get; set; } = "";
}

/// <summary>梯形图程序（集合）：具名的梯级列表，多个集合按列表顺序全部参与扫描。</summary>
public sealed class LadderProgram
{
    /// <summary>集合名称，显示在编辑器左侧列表。</summary>
    public string Name { get; set; } = "";

    /// <summary>梯级列表，按顺序参与扫描。</summary>
    public List<LadderRung> Rungs { get; } = new();

    /// <summary>本集合声明的自定义变量（$名 + X/Y/IR/HR 类型）；真实地址由引擎启动时统一分配。</summary>
    public List<LadderVariable> Variables { get; } = new();
}

/// <summary>一次扫描后单个梯级的导通状态快照（供 UI 高亮）。</summary>
public sealed class LadderScanResult
{
    /// <summary>每个触点槽的导通显示：该槽"有电流过"时为 true。</summary>
    public required bool[] SlotLit { get; init; }

    /// <summary>线圈端是否有功率（梯级能流结果）。</summary>
    public bool OutputLit { get; set; }
}
