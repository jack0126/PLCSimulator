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
    /// <summary>coil / set / rst / add / sub / mul / div / mod / mov</summary>
    public string Type { get; set; } = "";
    /// <summary>目标地址面板记法（coil/set/rst 为 X/Y，寄存器操作线圈为 IR/HR）。</summary>
    public string Target { get; set; } = "";

    /// <summary>寄存器操作线圈：操作数常量（未给 Operand 时生效，0~65535）。</summary>
    public int Value { get; set; }

    /// <summary>寄存器操作线圈：操作数寄存器地址（IR00 / HR01 等，给了则优先于 Value）。</summary>
    public string? Operand { get; set; }
}

/// <summary>
/// 梯形图 XML 存取：地址用 X00 / Y00 / IR00 / HR00 面板记法，
/// 校验错误以文本返回调用方，不抛异常。根元素 <LadderProgram>（单集合文件）。
/// </summary>
public static class LadderXml
{
    private const string ProgramElementName = "LadderProgram";
    private const string VariableElementName = "Variable";
    private const string RungElementName = "Rung";
    private const string ContactElementName = "Contact";
    private const string OutputElementName = "Output";

    /// <summary>寄存器操作线圈类型（保存时写 Value/Operand 属性）。</summary>
    private static readonly HashSet<string> s_wordOpCoilTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "sub", "mul", "div", "mod", "mov",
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
        if (dto.Contacts.Count > LadderRung.ContactSlots)
        {
            errors.Add($"触点数量 {dto.Contacts.Count} 超过上限 {LadderRung.ContactSlots}");
        }
        var rung = new LadderRung { Enabled = dto.Enabled, Comment = dto.Comment ?? "" };
        for (int s = 0; s < Math.Min(dto.Contacts.Count, LadderRung.ContactSlots); s++)
        {
            LadderContactDto c = dto.Contacts[s];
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
        if (dto.Output is { } output && !string.IsNullOrWhiteSpace(output.Type))
        {
            if (!LadderKinds.TryParseCoil(output.Type, out CoilKind kind) || kind == CoilKind.None)
            {
                errors.Add($"线圈类型无效：\"{output.Type}\"（支持 coil/set/rst/add/sub/mul/div/mod/mov）");
            }
            else if (kind.IsWordOp())
            {
                if (!TryValidateRef(output.Target, needWord: true, variables, out string? destVariable, out TargetRef wordTarget, out string wordError))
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
            else if (!TryValidateRef(output.Target, needWord: false, variables, out string? bitVariable, out TargetRef target, out string targetError))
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

    /// <summary>解析梯形图地址文本（X/Y/IR/HR 面板记法），区隔校验由 TryValidate* 完成。</summary>
    public static bool TryParseTarget(string? text, out TargetRef target)
        => TargetRef.TryParse(text, out target);

    /// <summary>位地址显示格式：离散输入 → X00，线圈 → Y05。</summary>
    public static string FormatBitAddress(TargetRef target) => target.Area switch
    {
        DataArea.DiscreteInput => $"X{target.Address:D2}",
        DataArea.Coil => $"Y{target.Address:D2}",
        _ => target.ToString(),
    };

    /// <summary>寄存器地址显示格式：输入寄存器 → IR100，保持寄存器 → HR00。</summary>
    public static string FormatWordAddress(TargetRef target) => target.Area switch
    {
        DataArea.InputRegister => $"IR{target.Address:D2}",
        DataArea.HoldingRegister => $"HR{target.Address:D2}",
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

    /// <summary>校验触点/线圈目标引用：$开头按变量名查声明表（类型区须匹配 needWord）；否则按面板记法地址解析。
    /// 命中变量时 variableName 返回 $名、target 为 default（引擎启动时分配并回写真实地址）。</summary>
    public static bool TryValidateRef(
        string? text, bool needWord, IReadOnlyDictionary<string, LadderVariable>? variables,
        out string? variableName, out TargetRef target, out string error)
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
                error = $"变量 {name} 是 {LadderVariable.AreaText(variable.Area)} 区，此处需要{(needWord ? "寄存器区（IR/HR）" : "位区（X/Y）")}";
                return false;
            }
            variableName = name[1..];
            error = "";
            return true;
        }
        bool ok = needWord
            ? TryValidateWordTarget(text, out target, out error)
            : TryValidateBitTarget(text, out target, out error);
        return ok;
    }

    /// <summary>校验寄存器区地址引用（IR00 / HR00，且不超过 Modbus 地址空间）。</summary>
    public static bool TryValidateWordTarget(string? text, out TargetRef target, out string error)
    {
        if (!TargetRef.TryParse(text, out target))
        {
            error = $"操作数地址无效：\"{text}\"（应为 IR00 / HR00 格式）";
            return false;
        }
        if (target.IsBitArea)
        {
            error = $"比较元件操作数必须是寄存器区（IR/HR），当前 {text}";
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

    /// <summary>校验位区地址引用（X00 / Y00 格式，且不超过 Modbus 地址空间）。</summary>
    public static bool TryValidateBitTarget(string? text, out TargetRef target, out string error)
    {
        if (!TryParseTarget(text, out target))
        {
            error = $"地址无效：\"{text}\"（应为 X00 / Y00 格式）";
            return false;
        }
        if (!target.IsBitArea)
        {
            error = $"地址 {text} 不是位区（梯形图仅支持 X 输入 / Y 输出）";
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

    /// <summary>模型 → DTO：空槽不序列化（引擎中空槽直通，载入后触点按序紧凑排列，电路逻辑不变），地址统一格式化为面板记法；$变量引用原样写 Target/Operand。</summary>
    public static LadderProgramDto ToDto(LadderProgram program)
    {
        var dto = new LadderProgramDto { Name = program.Name };
        foreach (var variable in program.Variables)
        {
            dto.Variables.Add(new LadderVariableDto
            {
                Name = variable.Name,
                Area = LadderVariable.AreaText(variable.Area),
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
            // 空槽不输出 <Contact> 元素；解析端仍兼容旧文件中的 <Contact Type="" /> 空占位
            for (int s = 0; s < rung.Contacts.Length; s++)
            {
                if (rung.Contacts[s] is not { } c || c.Kind == ContactKind.None)
                {
                    continue;
                }
                rungDto.Contacts.Add(c.Kind switch
                {
                    ContactKind.Cmp => new LadderContactDto
                    {
                        Type = LadderKinds.Cmp,
                        Target = c.Variable is { } cmpVar ? LadderVariableName.ToRef(cmpVar) : FormatWordAddress(c.Target!.Value),
                        Op = OpToText(c.Op),
                        Value = c.CompareValue,
                    },
                    ContactKind.Inv => new LadderContactDto { Type = LadderKinds.Inv },
                    _ => new LadderContactDto
                    {
                        Type = LadderKinds.ContactText(c.Kind),
                        Target = c.Variable is { } bitVar ? LadderVariableName.ToRef(bitVar) : (c.Target is { } t ? FormatBitAddress(t) : ""),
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
                        : output.Kind.IsWordOp() ? FormatWordAddress(output.Target) : FormatBitAddress(output.Target),
                };
                if (output.Kind.IsWordOp())
                {
                    if (output.OperandVariable is { } opVariable)
                    {
                        coilDto.Operand = LadderVariableName.ToRef(opVariable);
                    }
                    else if (output.RegisterOperand is { } reg)
                    {
                        coilDto.Operand = FormatWordAddress(reg);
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
