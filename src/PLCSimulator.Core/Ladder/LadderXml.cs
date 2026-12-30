using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using PLCSimulator.Core.Data;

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

/// <summary>
/// 梯形图 XML 存取：保存恒用规范记法 X00 / Y00 / IR00 / HR00（不随面板端口名自定义变化），
/// 载入后按 <see cref="Notation"/> 当前端口名展示使用（规范名亦恒可解析），
/// 校验错误以文本返回调用方，不抛异常。根元素 <LadderProgram>（单集合文件）。
/// </summary>
public static class LadderXml
{
    private const string ProgramElementName = "LadderProgram";
    private const string VariableElementName = "Variable";
    private const string RungElementName = "Rung";
    private const string ContactElementName = "Contact";
    private const string OutputElementName = "Output";
    private const string WireElementName = "Wire";

    /// <summary>寄存器操作线圈类型（保存时写 Value/Operand 属性）。</summary>
    private static readonly HashSet<string> s_wordOpCoilTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "sub", "mul", "div", "mod", "mov", "and", "or", "xor",
    };

    /// <summary>将程序序列化为 XML 文本（含声明头，单集合文件）。</summary>
    public static string Save(LadderProgram program)
        => new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            ProgramToXml(ToDto(program))).ToString(SaveOptions.None);

    /// <summary>解析梯形图 XML（根元素 LadderProgram）。返回合法程序与逐条错误描述（含梯级序号）。</summary>
    public static (LadderProgram Program, List<string> Errors) Parse(string xml)
    {
        var errors = new List<string>();
        XElement? root;
        try
        {
            root = XDocument.Parse(xml).Root;
        }
        catch (XmlException ex)
        {
            errors.Add($"XML 解析失败：{ex.Message}");
            return (new LadderProgram(), errors);
        }
        if (root is null)
        {
            errors.Add("XML 中没有内容");
            return (new LadderProgram(), errors);
        }
        if (root.Name.LocalName != ProgramElementName)
        {
            errors.Add($"根元素应为 <{ProgramElementName}>，当前 <{root.Name.LocalName}>");
            return (new LadderProgram(), errors);
        }
        var (dto, xmlErrors) = ProgramDtoFromXml(root);
        errors.AddRange(xmlErrors);
        return (CreateProgram(dto, errors), errors);
    }

    /// <summary>XML 元素 → DTO：仅做属性级解析，非法属性以文本报错并跳过该元件。</summary>
    private static (LadderProgramDto Dto, List<string> Errors) ProgramDtoFromXml(XElement el)
    {
        var errors = new List<string>();
        var dto = new LadderProgramDto { Name = (string?)el.Attribute("Name") ?? "" };
        foreach (var variableEl in el.Elements(VariableElementName))
        {
            dto.Variables.Add(new LadderVariableDto
            {
                Name = (string?)variableEl.Attribute("Name") ?? "",
                Area = (string?)variableEl.Attribute("Area") ?? "",
                Description = (string?)variableEl.Attribute("Description"),
            });
        }
        foreach (var rungEl in el.Elements(RungElementName))
        {
            var (rungDto, rungErrors) = RungDtoFromXml(rungEl, dto.Rungs.Count);
            errors.AddRange(rungErrors);
            dto.Rungs.Add(rungDto);
        }
        return (dto, errors);
    }

    private static (LadderRungDto Dto, List<string> Errors) RungDtoFromXml(XElement el, int rungIndex)
    {
        var errors = new List<string>();
        var dto = new LadderRungDto { Comment = (string?)el.Attribute("Comment") };
        var enabledAttr = el.Attribute("Enabled");
        if (enabledAttr is not null)
        {
            if (!bool.TryParse(enabledAttr.Value, out bool enabled))
            {
                enabled = true;
                errors.Add($"梯级[{rungIndex}] Enabled 属性无效：\"{enabledAttr.Value}\"（应为 true/false）");
            }
            dto.Enabled = enabled;
        }
        foreach (var wireEl in el.Elements(WireElementName))
        {
            // 新格式：<Wire Col="n" Kind="branch|sink|sinkthru"/>，每列一个子元素
            var colAttr = wireEl.Attribute("Col");
            var kindAttr = wireEl.Attribute("Kind");
            if (kindAttr is null || !LadderKinds.TryParseWire(kindAttr.Value, out WireKind wireKind))
            {
                errors.Add($"梯级[{rungIndex}] <Wire> 元素无效，该连线已忽略");
                continue;
            }
            if (wireKind == WireKind.None)
            {
                // "none" 是 TryParseWire 的合法输入，语义即无连线：等同未声明，静默跳过不报错
                continue;
            }
            if (colAttr is null
                || !int.TryParse(colAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int col)
                || col is < 0 or >= LadderRung.ContactSlots)
            {
                errors.Add($"梯级[{rungIndex}] <Wire> 元素无效，该连线已忽略");
                continue;
            }
            if (dto.Wires.Any(w => w.Col == col))
            {
                errors.Add($"梯级[{rungIndex}] 第 {col + 1} 列重复定义连线，后者已忽略");
                continue;
            }
            dto.Wires.Add(new LadderWireDto { Col = col, Kind = LadderKinds.WireText(wireKind) });
        }
        if (dto.Wires.Count == 0)
        {
            var wireAttr = el.Attribute("Wire");
            if (wireAttr is not null)
            {
                if (int.TryParse(wireAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wireSlot)
                    && wireSlot is >= 0 and < LadderRung.ContactSlots)
                {
                    var kindAttr = el.Attribute("WireKind");
                    string kindAttrText = (string?)kindAttr ?? "";
                    string? kindText = kindAttr switch
                    {
                        // 兼容早期格式：WireSource="true"=branch，成员统一按 sinkthru（链尾无副作用，行为一致）
                        null => (string?)el.Attribute("WireSource") == "true" ? LadderKinds.WireBranch : LadderKinds.WireSinkThru,
                        _ when LadderKinds.TryParseWire(kindAttrText, out WireKind wireKind) && wireKind != WireKind.None
                            => LadderKinds.WireText(wireKind),
                        _ => null,
                    };
                    if (kindText is null)
                    {
                        errors.Add($"梯级[{rungIndex}] WireKind 属性无效：\"{kindAttrText}\"，连线已忽略");
                    }
                    else
                    {
                        dto.Wires.Add(new LadderWireDto { Col = wireSlot, Kind = kindText });
                        dto.WiresFromLegacyAttribute = true;
                    }
                }
                else
                {
                    errors.Add($"梯级[{rungIndex}] Wire 属性无效：\"{wireAttr.Value}\"，连线已忽略");
                }
            }
        }
        int slot = 0;
        foreach (var contactEl in el.Elements(ContactElementName))
        {
            var contactDto = new LadderContactDto
            {
                Type = (string?)contactEl.Attribute("Type") ?? "",
                Target = (string?)contactEl.Attribute("Target") ?? "",
                Op = (string?)contactEl.Attribute("Op"),
            };
            var valueAttr = contactEl.Attribute("Value");
            if (valueAttr is not null)
            {
                if (int.TryParse(valueAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                {
                    contactDto.Value = value;
                }
                else
                {
                    // 常量非法：置为空槽占位以保留布局，错误以文本返回
                    contactDto = new LadderContactDto();
                    errors.Add($"梯级[{rungIndex}] 触点[{slot}] Value 属性无效：\"{valueAttr.Value}\"（应为整数）");
                }
            }
            dto.Contacts.Add(contactDto);
            slot++;
        }
        var outputEl = el.Element(OutputElementName);
        if (outputEl is not null)
        {
            var coilDto = new LadderCoilDto
            {
                Type = (string?)outputEl.Attribute("Type") ?? "",
                Target = (string?)outputEl.Attribute("Target") ?? "",
                Operand = (string?)outputEl.Attribute("Operand"),
            };
            var valueAttr = outputEl.Attribute("Value");
            if (valueAttr is not null)
            {
                if (int.TryParse(valueAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                {
                    coilDto.Value = value;
                }
                else
                {
                    coilDto = new LadderCoilDto();
                    errors.Add($"梯级[{rungIndex}] 线圈 Value 属性无效：\"{valueAttr.Value}\"（应为整数）");
                }
            }
            dto.Output = coilDto;
        }
        return (dto, errors);
    }

    private static XElement ProgramToXml(LadderProgramDto dto)
    {
        var programEl = new XElement(ProgramElementName, new XAttribute("Name", dto.Name));
        foreach (var variable in dto.Variables)
        {
            var variableEl = new XElement(VariableElementName,
                new XAttribute("Name", variable.Name),
                new XAttribute("Area", variable.Area));
            if (!string.IsNullOrEmpty(variable.Description))
            {
                variableEl.Add(new XAttribute("Description", variable.Description));
            }
            programEl.Add(variableEl);
        }
        foreach (var rung in dto.Rungs)
        {
            var rungEl = new XElement(RungElementName);
            if (!rung.Enabled)
            {
                rungEl.Add(new XAttribute("Enabled", "false"));
            }
            if (!string.IsNullOrEmpty(rung.Comment))
            {
                rungEl.Add(new XAttribute("Comment", rung.Comment));
            }
            foreach (var wire in rung.Wires)
            {
                rungEl.Add(new XElement(WireElementName,
                    new XAttribute("Col", wire.Col.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("Kind", wire.Kind)));
            }
            foreach (var c in rung.Contacts)
            {
                var contactEl = new XElement(ContactElementName, new XAttribute("Type", c.Type));
                if (!string.IsNullOrEmpty(c.Target))
                {
                    contactEl.Add(new XAttribute("Target", c.Target));
                }
                if (c.Op is { } op)
                {
                    contactEl.Add(new XAttribute("Op", op));
                }
                if (c.Type == "cmp")
                {
                    contactEl.Add(new XAttribute("Value", c.Value.ToString(CultureInfo.InvariantCulture)));
                }
                rungEl.Add(contactEl);
            }
            if (rung.Output is { } o && !string.IsNullOrEmpty(o.Type))
            {
                var outputEl = new XElement(OutputElementName, new XAttribute("Type", o.Type));
                if (!string.IsNullOrEmpty(o.Target))
                {
                    outputEl.Add(new XAttribute("Target", o.Target));
                }
                if (s_wordOpCoilTypes.Contains(o.Type))
                {
                    if (o.Operand is { } operand)
                    {
                        outputEl.Add(new XAttribute("Operand", operand));
                    }
                    else
                    {
                        outputEl.Add(new XAttribute("Value", o.Value.ToString(CultureInfo.InvariantCulture)));
                    }
                }
                rungEl.Add(outputEl);
            }
            programEl.Add(rungEl);
        }
        return programEl;
    }

    /// <summary>由 DTO 创建程序：先解析变量声明（名称/类型校验、重名跳过），再逐梯级校验，错误以文本收集，不抛异常。</summary>
    private static LadderProgram CreateProgram(LadderProgramDto dto, List<string> errors)
    {
        var program = new LadderProgram { Name = dto.Name };
        foreach (var variableDto in dto.Variables)
        {
            if (!LadderVariableName.TryNormalizeDeclaration(variableDto.Name, out string name))
            {
                errors.Add($"变量 \"{variableDto.Name}\" 名称无效（应以字母开头，仅字母与数字），已跳过");
                continue;
            }
            if (!LadderVariable.TryParseArea(variableDto.Area, out LadderVarArea area))
            {
                errors.Add($"变量 {name} 类型无效：\"{variableDto.Area}\"（应为 X / Y / IR / HR），已跳过");
                continue;
            }
            if (program.Variables.Any(v => v.Name == name))
            {
                errors.Add($"变量 {name} 重复声明，已跳过");
                continue;
            }
            program.Variables.Add(new LadderVariable { Name = name, Area = area, Description = variableDto.Description ?? "" });
        }
        var variables = program.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal);
        for (int i = 0; i < dto.Rungs.Count; i++)
        {
            var (rung, rungErrors) = CreateRung(dto.Rungs[i], variables);
            errors.AddRange(rungErrors.Select(e => $"梯级[{i}] {e}"));
            if (rung is not null)
            {
                program.Rungs.Add(rung);
            }
        }
        return program;
    }

    /// <summary>由 DTO 创建梯级。校验错误以文本返回，不抛异常。variables 为本集合的变量声明表（$引用查表校验类型区）。</summary>
    public static (LadderRung? Rung, List<string> Errors) CreateRung(
        LadderRungDto dto, IReadOnlyDictionary<string, LadderVariable>? variables = null)
    {
        var errors = new List<string>();
        var rung = new LadderRung { Enabled = dto.Enabled, Comment = dto.Comment ?? "" };
        foreach (var wire in dto.Wires)
        {
            if (wire.Col is >= 0 and < LadderRung.ContactSlots
                && LadderKinds.TryParseWire(wire.Kind, out WireKind wireKind) && wireKind != WireKind.None)
            {
                rung.Wires[wire.Col] = wireKind; // 同列重复时后者覆盖（解析端已报错去重，此处仅防御性兜底）
            }
            else
            {
                errors.Add($"并联连线无效（列 {wire.Col}，类型 \"{wire.Kind}\"），已忽略");
            }
        }
        var contacts = dto.Contacts;
        bool legacyAttr = dto.WiresFromLegacyAttribute;
        // 旧紧凑布局（无空槽占位）带连线：触点按列位重排——从最右切断列（直通/接入）与最左接入列的右侧起排，
        // 顺序排列并跳过全部连线列；否则紧凑排列会撞上连线列或落入新语义下的断开区。
        // <Wire> 子元素（新格式）按列位直读（占位即空槽，全部非空才重排）；旧 Wire 属性格式从不写占位，
        // 混合出现的占位视为手写残留：剥离占位后仍按紧凑重排，避免残留占位使触点撞上连线列而被整梯级丢弃
        var effective = rung.HasWire && legacyAttr
            ? [.. contacts.Where(c => !string.IsNullOrWhiteSpace(c.Type))]
            : contacts;
        if (rung.HasWire && contacts.Count > 0
            && (legacyAttr ? effective.Count > 0 : effective.All(c => !string.IsNullOrWhiteSpace(c.Type))))
        {
            var positioned = new LadderContactDto[LadderRung.ContactSlots];
            for (int i = 0; i < positioned.Length; i++)
            {
                positioned[i] = new LadderContactDto();
            }
            int firstSink = rung.FirstSinkColumn();
            // 直通/接入列切断或覆盖左右能流：触点须排在最右切断列之后才可能到达线圈（接入列从上方注能）；
            // 最右切断列是直通时其右侧无从取电，重排无法保证合法，给出迁移提示后按原起点排列由校验兜底
            int rightmostCut = Array.FindLastIndex(rung.Wires,
                static k => k is WireKind.Thru or WireKind.Sink or WireKind.SinkThru);
            int slot = firstSink >= 0 ? firstSink + 1 : 0;
            if (rightmostCut >= 0)
            {
                if (rung.Wires[rightmostCut] == WireKind.Thru)
                {
                    errors.Add("旧格式梯级最右连线为直通连线：触点无法自动重排到可到达线圈的列位，请手动调整触点位置");
                }
                else
                {
                    slot = Math.Max(slot, rightmostCut + 1);
                }
            }
            foreach (var c in effective)
            {
                while (slot < LadderRung.ContactSlots && rung.Wires[slot] != WireKind.None)
                {
                    slot++; // 跳过连线列
                }
                if (slot >= LadderRung.ContactSlots)
                {
                    errors.Add($"触点数量 {effective.Count} 超过连线后可用槽位");
                    break;
                }
                positioned[slot] = c;
                slot++;
            }
            contacts = [.. positioned];
        }
        else if (contacts.Count > LadderRung.ContactSlots)
        {
            errors.Add($"触点数量 {contacts.Count} 超过上限 {LadderRung.ContactSlots}");
        }
        for (int s = 0; s < Math.Min(contacts.Count, LadderRung.ContactSlots); s++)
        {
            LadderContactDto c = contacts[s];
            bool isCmp = c.Type.Trim().Equals("cmp", StringComparison.OrdinalIgnoreCase);
            if (!LadderKinds.TryParseContact(c.Type, out ContactKind kind))
            {
                errors.Add($"触点[{s}] 类型无效：\"{c.Type}\"（支持 no/nc/re/fe/cmp/inv/or）");
                continue;
            }
            if (kind == ContactKind.None)
            {
                continue;
            }
            if (kind == ContactKind.Inv)
            {
                rung.Contacts[s] = new LadderContact(ContactKind.Inv, null);
                continue;
            }
            if (isCmp)
            {
                if (!TryParseOp(c.Op, out CmpOp op, out string opError))
                {
                    errors.Add($"触点[{s}] {opError}");
                    continue;
                }
                if (c.Value is < 0 or > 65535)
                {
                    errors.Add($"触点[{s}] 比较常量 {c.Value} 超出范围（0~65535）");
                    continue;
                }
                if (!TryValidateRef(c.Target, needWord: true, variables, out string? cmpVariable, out TargetRef wordTarget, out string wordError))
                {
                    errors.Add($"触点[{s}] {wordError}");
                    continue;
                }
                rung.Contacts[s] = cmpVariable is not null
                    ? new LadderContact(kind, null, op, c.Value, cmpVariable)
                    : new LadderContact(kind, wordTarget, op, c.Value);
                continue;
            }
            if (kind is ContactKind.Re or ContactKind.Fe && string.IsNullOrWhiteSpace(c.Target))
            {
                // 边沿触点地址留空：检测本触点上游能流的边沿，无需位地址
                rung.Contacts[s] = new LadderContact(kind, null);
                continue;
            }
            if (!TryValidateRef(c.Target, needWord: false, variables, out string? variable, out TargetRef target, out string targetError))
            {
                errors.Add($"触点[{s}] {targetError}");
                continue;
            }
            rung.Contacts[s] = variable is not null
                ? new LadderContact(kind, null, Variable: variable)
                : new LadderContact(kind, target);
        }
        for (int c = 0; c < rung.Wires.Length; c++)
        {
            if (rung.Wires[c] != WireKind.None && rung.Contacts[c] is not null)
            {
                errors.Add($"第 {c + 1} 列连线与触点互斥（该列连线上放了元件）");
            }
        }
        if (dto.Output is { } output && !string.IsNullOrWhiteSpace(output.Type))
        {
            if (!LadderKinds.TryParseCoil(output.Type, out CoilKind kind) || kind == CoilKind.None)
            {
                errors.Add($"线圈类型无效：\"{output.Type}\"（支持 coil/set/rst/add/sub/mul/div/mod/mov/and/or/xor）");
            }
            else if (kind.IsWordOp())
            {
                if (!TryValidateRef(output.Target, needWord: true, variables, out string? destVariable, out TargetRef wordTarget, out string wordError, wordMustBeHr: true))
                {
                    errors.Add($"线圈 {wordError}");
                }
                else if (!string.IsNullOrWhiteSpace(output.Operand))
                {
                    if (!TryValidateRef(output.Operand, needWord: true, variables, out string? operandVariable, out TargetRef regOperand, out string operandError))
                    {
                        errors.Add($"线圈操作数 {operandError}");
                    }
                    else
                    {
                        rung.Output = operandVariable is not null
                            ? new LadderCoil(kind, wordTarget, 0, null, destVariable, operandVariable)
                            : new LadderCoil(kind, wordTarget, 0, regOperand, destVariable);
                    }
                }
                else if (output.Value is < 0 or > 65535)
                {
                    errors.Add($"线圈操作数常量 {output.Value} 超出范围（0~65535）");
                }
                else
                {
                    rung.Output = new LadderCoil(kind, wordTarget, output.Value, null, destVariable);
                }
            }
            else if (!TryValidateRef(output.Target, needWord: false, variables, out string? bitVariable, out TargetRef target, out string targetError, bitMustBeCoil: true))
            {
                errors.Add($"线圈 {targetError}");
            }
            else
            {
                rung.Output = bitVariable is not null
                    ? new LadderCoil(kind, default, 0, null, bitVariable)
                    : new LadderCoil(kind, target);
            }
        }
        return (errors.Count == 0 ? rung : null, errors);
    }

    /// <summary>解析梯形图地址文本（面板记法：规范名 X/Y/IR/HR 恒可用，自定义端口名等价），
    /// 区隔校验由 TryValidate* 完成。</summary>
    public static bool TryParseTarget(string? text, out TargetRef target)
        => TargetRef.TryParse(text, out target);

    /// <summary>按规范记法（恒为 X/Y/IR/HR 前缀）格式化地址，XML 写盘专用：
    /// 面板记法前缀改名不影响已保存梯形图的可解析性。</summary>
    public static string FormatCanonicalAddress(TargetRef target) => $"{Notation.CanonicalFor(target.Area)}{target.Address:D2}";

    /// <summary>位地址显示格式（前缀跟随 Notation 当前配置）。</summary>
    public static string FormatBitAddress(TargetRef target) => target.Area switch
    {
        DataArea.DiscreteInput => $"{Notation.Input}{target.Address:D2}",
        DataArea.Coil => $"{Notation.Output}{target.Address:D2}",
        _ => target.ToString(),
    };

    /// <summary>寄存器地址显示格式：输入寄存器 → IR100，保持寄存器 → HR00（前缀跟随 <see cref="Notation"/>）。</summary>
    public static string FormatWordAddress(TargetRef target) => target.Area switch
    {
        DataArea.InputRegister => $"{Notation.InputRegister}{target.Address:D2}",
        DataArea.HoldingRegister => $"{Notation.HoldingRegister}{target.Address:D2}",
        _ => target.ToString(),
    };

    /// <summary>解析比较运算符：eq/ne/gt/lt/ge/le。</summary>
    public static bool TryParseOp(string? text, out CmpOp op, out string error)
    {
        op = text?.Trim().ToLowerInvariant() switch
        {
            "eq" or "=" => CmpOp.Eq,
            "ne" or "<>" or "!=" => CmpOp.Ne,
            "gt" or ">" => CmpOp.Gt,
            "lt" or "<" => CmpOp.Lt,
            "ge" or ">=" => CmpOp.Ge,
            "le" or "<=" => CmpOp.Le,
            _ => (CmpOp)(-1),
        };
        if ((int)op == -1)
        {
            error = $"比较运算符无效：\"{text}\"（支持 eq/ne/gt/lt/ge/le，也接受 =/<>/>/</>=/<= 符号）";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>运算符显示符号：eq → =，ge → ≥ 等。</summary>
    public static string FormatOp(CmpOp op) => op switch
    {
        CmpOp.Eq => "=",
        CmpOp.Ne => "<>",
        CmpOp.Gt => ">",
        CmpOp.Lt => "<",
        CmpOp.Ge => "≥",
        _ => "≤",
    };

    /// <summary>比较运算符 XML 文本（保存用，符号形式）。</summary>
    public static string OpToText(CmpOp op) => op switch
    {
        CmpOp.Eq => "eq",
        CmpOp.Ne => "ne",
        CmpOp.Gt => "gt",
        CmpOp.Lt => "lt",
        CmpOp.Ge => "ge",
        _ => "le",
    };

    /// <summary>校验触点/线圈目标引用：$开头按变量名查声明表（类型区须匹配 needWord/bitMustBeCoil/wordMustBeHr）；
    /// 否则按面板记法地址解析。bitMustBeCoil=true 时位目标只接受线圈区 Y（线圈/置位/复位输出）；
    /// wordMustBeHr=true 时寄存器目标只接受保持寄存器区 HR（赋值/运算线圈输出），
    /// 两者对应的变量引用也须为 Y/HR 类型。命中变量时 variableName 返回 $名、target 为 default（引擎启动时分配并回写真实地址）。</summary>
    public static bool TryValidateRef(
        string? text, bool needWord, IReadOnlyDictionary<string, LadderVariable>? variables,
        out string? variableName, out TargetRef target, out string error,
        bool bitMustBeCoil = false, bool wordMustBeHr = false)
    {
        variableName = null;
        target = default;
        string trimmed = text?.Trim() ?? "";
        if (trimmed.StartsWith('$'))
        {
            if (!LadderVariableName.TryNormalize(trimmed, out string name))
            {
                error = $"变量名无效：\"{trimmed}\"（引用应写作 $变量名：$ 去掉后即为声明的变量名，以字母开头，仅字母与数字）";
                return false;
            }
            // 查表与模型记录均使用裸名（$ 仅是引用记法）
            if (variables is null || !variables.TryGetValue(name[1..], out LadderVariable? variable))
            {
                error = $"变量 {name} 未在集合中声明（请先在集合的变量定义中声明）";
                return false;
            }
            if (variable.IsWordArea != needWord)
            {
                error = $"变量 {name} 是 {LadderVariable.AreaText(variable.Area)} 区，此处需要{(needWord ? $"寄存器区（{Notation.InputRegister}/{Notation.HoldingRegister}）" : $"位区（{Notation.Input}/{Notation.Output}）")}";
                return false;
            }
            if (!needWord && bitMustBeCoil && variable.Area != LadderVarArea.Y)
            {
                error = $"变量 {name} 是 {LadderVariable.AreaText(variable.Area)} 区，线圈/置位/复位输出只能写入线圈区（{Notation.Output}）";
                return false;
            }
            if (needWord && wordMustBeHr && variable.Area != LadderVarArea.HR)
            {
                error = $"变量 {name} 是 {LadderVariable.AreaText(variable.Area)} 区，赋值/运算线圈目标只能写入保持寄存器区（{Notation.HoldingRegister}）";
                return false;
            }
            variableName = name[1..];
            error = "";
            return true;
        }
        if (needWord)
        {
            if (!TryValidateWordTarget(text, out target, out error))
            {
                return false;
            }
            if (wordMustBeHr && target.Area != DataArea.HoldingRegister)
            {
                error = $"赋值/运算线圈目标只能写入保持寄存器区（{Notation.HoldingRegister}00 格式），当前 {text}";
                return false;
            }
            error = "";
            return true;
        }
        if (!TryValidateBitTarget(text, out target, out error))
        {
            return false;
        }
        if (bitMustBeCoil && target.Area != DataArea.Coil)
        {
            error = $"线圈/置位/复位输出只能写入线圈区（{Notation.Output}00 格式），当前 {text}";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>校验寄存器区地址引用（IR00 / HR00 记法，且不超过 Modbus 地址空间）；文案保持元件中性，
    /// 调用方（比较触点/线圈目标/线圈操作数）负责拼接上下文前缀。</summary>
    public static bool TryValidateWordTarget(string? text, out TargetRef target, out string error)
    {
        if (!TargetRef.TryParse(text, out target))
        {
            error = $"寄存器地址无效：\"{text}\"（应为 {Notation.InputRegister}00 / {Notation.HoldingRegister}00 格式）";
            return false;
        }
        if (target.IsBitArea)
        {
            error = $"目标/操作数必须是寄存器区（{Notation.InputRegister}/{Notation.HoldingRegister}），当前 {text}";
            return false;
        }
        if (target.Address > 65535)
        {
            error = $"地址 {text} 超出 Modbus 地址空间（0~65535）";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>校验位区地址引用（X00 / Y00 记法，且不超过 Modbus 地址空间）。</summary>
    public static bool TryValidateBitTarget(string? text, out TargetRef target, out string error)
    {
        if (!TryParseTarget(text, out target))
        {
            error = $"地址无效：\"{text}\"（应为 {Notation.Input}00 / {Notation.Output}00 格式）";
            return false;
        }
        if (!target.IsBitArea)
        {
            error = $"地址 {text} 不是位区（梯形图仅支持 {Notation.Input} 输入 / {Notation.Output} 输出）";
            return false;
        }
        if (target.Address > 65535)
        {
            error = $"地址 {text} 超出 Modbus 地址空间（0~65535）";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>模型 → DTO：空槽不序列化（引擎中空槽直通，载入后触点按序紧凑排列，电路逻辑不变），地址统一格式化为规范记法
    /// （X/Y/IR/HR，不随面板记法前缀改名变化）；$变量引用原样写 Target/Operand。</summary>
    public static LadderProgramDto ToDto(LadderProgram program)
    {
        var dto = new LadderProgramDto { Name = program.Name };
        foreach (var variable in program.Variables)
        {
            dto.Variables.Add(new LadderVariableDto
            {
                Name = variable.Name,
                Area = LadderVariable.CanonicalAreaText(variable.Area),
                Description = string.IsNullOrEmpty(variable.Description) ? null : variable.Description,
            });
        }
        foreach (var rung in program.Rungs)
        {
            var rungDto = new LadderRungDto
            {
                Enabled = rung.Enabled,
                Comment = string.IsNullOrEmpty(rung.Comment) ? null : rung.Comment,
            };
            for (int c = 0; c < rung.Wires.Length; c++)
            {
                if (rung.Wires[c] != WireKind.None)
                {
                    rungDto.Wires.Add(new LadderWireDto { Col = c, Kind = LadderKinds.WireText(rung.Wires[c]) });
                }
            }
            // 空槽不输出 <Contact> 元素；解析端仍兼容旧文件中的 <Contact Type="" /> 空占位。
            // 带连线的梯级例外：全部槽位按列写出（空槽写占位），紧凑排列会撞连线列或使触点落入断开区
            bool hasWire = rung.HasWire;
            for (int s = 0; s < rung.Contacts.Length; s++)
            {
                if (rung.Contacts[s] is not { } c || c.Kind == ContactKind.None)
                {
                    if (hasWire)
                    {
                        rungDto.Contacts.Add(new LadderContactDto());
                    }
                    continue;
                }
                rungDto.Contacts.Add(c.Kind switch
                {
                    ContactKind.Cmp => new LadderContactDto
                    {
                        Type = LadderKinds.Cmp,
                        Target = c.Variable is { } cmpVar ? LadderVariableName.ToRef(cmpVar) : FormatCanonicalAddress(c.Target!.Value),
                        Op = OpToText(c.Op),
                        Value = c.CompareValue,
                    },
                    ContactKind.Inv => new LadderContactDto { Type = LadderKinds.Inv },
                    _ => new LadderContactDto
                    {
                        Type = LadderKinds.ContactText(c.Kind),
                        Target = c.Variable is { } bitVar ? LadderVariableName.ToRef(bitVar) : (c.Target is { } t ? FormatCanonicalAddress(t) : ""),
                    },
                });
            }
            if (rung.Output is { } output && output.Kind != CoilKind.None)
            {
                var coilDto = new LadderCoilDto
                {
                    Type = LadderKinds.CoilText(output.Kind),
                    Target = output.Variable is { } destVar
                        ? LadderVariableName.ToRef(destVar)
                        : FormatCanonicalAddress(output.Target),
                };
                if (output.Kind.IsWordOp())
                {
                    if (output.OperandVariable is { } opVariable)
                    {
                        coilDto.Operand = LadderVariableName.ToRef(opVariable);
                    }
                    else if (output.RegisterOperand is { } reg)
                    {
                        coilDto.Operand = FormatCanonicalAddress(reg);
                    }
                    else
                    {
                        coilDto.Value = output.ConstOperand;
                    }
                }
                rungDto.Output = coilDto;
            }
            dto.Rungs.Add(rungDto);
        }
        return dto;
    }
}
