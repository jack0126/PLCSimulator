using System.Globalization;
using System.Xml.Linq;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>
/// <see cref="LadderXml"/> 的序列化部分：模型 → DTO → XML 元素树。
/// </summary>
public static partial class LadderXml
{
    /// <summary>寄存器操作线圈类型（保存时写 Value/Operand 属性）。</summary>
    private static readonly HashSet<string> s_wordOpCoilTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "sub", "mul", "div", "mod", "mov", "and", "or", "xor",
    };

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
