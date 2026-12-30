namespace PLCSimulator.Core.Ladder;

/// <summary>梯形图集合传输对象（对应根元素 <c>&lt;LadderProgram&gt;</c>，仅承载 XML 字段）。</summary>
public sealed class LadderProgramDto
{
    /// <summary>集合名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>自定义变量声明列表。</summary>
    public List<LadderVariableDto> Variables { get; set; } = new();
    /// <summary>梯级列表。</summary>
    public List<LadderRungDto> Rungs { get; set; } = new();
}

/// <summary>自定义变量传输对象（对应 <c>&lt;Variable&gt;</c> 元素）。</summary>
public sealed class LadderVariableDto
{
    /// <summary>变量名（含 $ 前缀）。</summary>
    public string Name { get; set; } = "";
    /// <summary>所属区文本：X / Y / IR / HR。</summary>
    public string Area { get; set; } = "";
    /// <summary>变量说明（未填写为 null，保存时不写属性）。</summary>
    public string? Description { get; set; }
}

/// <summary>梯级传输对象（对应 <c>&lt;Rung&gt;</c> 元素）。</summary>
public sealed class LadderRungDto
{
    /// <summary>梯级是否启用。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>触点列表（仅含实际元件，空槽不序列化；载入时按序紧凑排列）。</summary>
    public List<LadderContactDto> Contacts { get; set; } = new();
    /// <summary>线圈输出；null 表示无输出。</summary>
    public LadderCoilDto? Output { get; set; }

    /// <summary>梯级说明（未填写为 null，保存时不写属性）。</summary>
    public string? Comment { get; set; }

    /// <summary>并联连线列表（对应 <c>&lt;Wire&gt;</c> 子元素；旧单列属性格式载入时归入此列表）。</summary>
    public List<LadderWireDto> Wires { get; set; } = new();

    /// <summary>连线是否来自旧单列 Wire 属性格式（仅解析端内部使用，不落盘）。
    /// 旧属性格式从不写空槽占位，占位即手写残留——供 ToModel 区分紧凑/按列位布局。</summary>
    public bool WiresFromLegacyAttribute { get; set; }
}

/// <summary>并联连线传输对象（对应 <c>&lt;Wire&gt;</c> 元素）。</summary>
public sealed class LadderWireDto
{
    /// <summary>所在触点槽列序号（0 起）。</summary>
    public int Col { get; set; }

    /// <summary>连线类型文本：branch / sink / sinkthru / thru。</summary>
    public string Kind { get; set; } = "";
}

/// <summary>触点传输对象（对应 <c>&lt;Contact&gt;</c> 元素）。</summary>
public sealed class LadderContactDto
{
    /// <summary>no / nc / re / fe / cmp / inv / or</summary>
    public string Type { get; set; } = "";
    /// <summary>目标地址面板记法（no/nc/or 为 X/Y，cmp 为 IR/HR，inv 无地址；re/fe 可留空表示能流边沿）。</summary>
    public string Target { get; set; } = "";

    /// <summary>cmp 专用：eq / ne / gt / lt / ge / le</summary>
    public string? Op { get; set; }

    /// <summary>cmp 专用：比较常量（0~65535）</summary>
    public int Value { get; set; }
}

/// <summary>线圈传输对象（对应 <c>&lt;Output&gt;</c> 元素）。</summary>
public sealed class LadderCoilDto
{
    /// <summary>coil / set / rst / add / sub / mul / div / mod / mov / and / or / xor</summary>
    public string Type { get; set; } = "";
    /// <summary>目标地址面板记法（coil/set/rst 只允许 Y，寄存器操作线圈只允许 HR）。</summary>
    public string Target { get; set; } = "";

    /// <summary>寄存器操作线圈：操作数常量（未给 Operand 时生效，0~65535）。</summary>
    public int Value { get; set; }

    /// <summary>寄存器操作线圈：操作数寄存器地址（IR00 / HR01 等，给了则优先于 Value）。</summary>
    public string? Operand { get; set; }
}
