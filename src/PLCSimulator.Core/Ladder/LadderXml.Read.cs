using System.Globalization;
using System.Xml.Linq;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>
/// <see cref="LadderXml"/> 的反序列化部分：XML 元素 → DTO（属性级解析与旧格式兼容）→
/// 核心模型（变量声明校验、带连线梯级的触点按列位重排、逐元件地址校验）。
/// </summary>
public static partial class LadderXml
{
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
}
