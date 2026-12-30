using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>
/// <see cref="LadderXml"/> 的地址与运算符部分：面板记法地址解析/格式化（规范记法与
/// <see cref="Notation"/> 当前端口名双轨）、比较运算符解析与显示、触点/线圈目标引用校验（$变量查表）。
/// 供序列化两端与 App 编辑校验共用。
/// </summary>
public static partial class LadderXml
{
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
}
