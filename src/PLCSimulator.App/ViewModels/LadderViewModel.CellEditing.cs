using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>
/// <see cref="LadderViewModel"/> 的单元格编辑部分：双击编辑对话框、右键快速菜单选类型、
/// 连线格设置/摘除，以及把单元格 VM 状态回写核心模型的统一入口 <see cref="ApplyRung"/>。
/// </summary>
public partial class LadderViewModel
{
    /// <summary>单元格双击：打开编辑对话框并回写模型（引擎运行中禁止编辑）。
    /// 放置不做连通性检查，断开区等违规布局由“启动/保存”前校验统一拦截。</summary>
    public void RequestEdit(LadderCellViewModel cell) => RequestEdit(cell, null);

    /// <summary>打开编辑对话框；presetKind 非空时预选该元件类型（右键快速菜单需补地址时跳转使用）。</summary>
    public void RequestEdit(LadderCellViewModel cell, string? presetKind)
    {
        if (IsEngineRunning)
        {
            _reporter.Report("梯形图引擎运行中，请先停止后再编辑");
            return;
        }
        // 连线格打开时预选对应连线选项（连线角色是梯级级状态，不占 Kind）
        string currentKind = cell.IsWire ? LadderCellEditViewModel.WireKeyFromRole(cell.WireRole) : cell.Kind;
        var current = new LadderCellEditModel
        {
            IsOutput = cell.IsOutput,
            Kind = presetKind ?? currentKind,
            Target = cell.Target,
            CmpOp = cell.CmpOp,
            CmpValue = cell.CmpValue,
            Operand = cell.Operand,
            Variables = SelectedCollection?.Model.Variables,
        };
        LadderCellEditModel? result = _dialogs.ShowLadderCellEdit(current);
        if (result is null)
        {
            return;
        }
        if (LadderCellEditViewModel.IsWireKey(result.Kind))
        {
            ApplyWire(cell, result.Kind);
            return;
        }
        if (result.Clear)
        {
            ApplyQuickKind(cell, "");
            return;
        }
        RemoveWireColumn(cell);
        cell.Kind = result.Kind;
        cell.Target = result.Target;
        cell.CmpOp = result.CmpOp;
        cell.CmpValue = result.CmpValue;
        cell.Operand = result.Operand;
        ApplyRung(cell.Rung);
        RefreshWires();
        RequestPersist();
    }

    /// <summary>右键快速菜单直接选择元件类型：清除/取反/连线即时生效；需要地址的类型
    /// 若当前目标对新类型仍合法则直接切换（如常开→常闭保留地址），否则打开已预选该类型的编辑对话框补地址
    /// （摘除本列连线推迟到确认变更后执行，取消对话框不改变任何数据）。</summary>
    public void RequestPickKind(LadderCellViewModel cell, string key)
    {
        if (IsEngineRunning)
        {
            _reporter.Report("梯形图引擎运行中，请先停止后再编辑");
            return;
        }
        if (LadderCellEditViewModel.IsWireKey(key))
        {
            ApplyWire(cell, key);
            return;
        }
        if (key.Length == 0 || key == "inv")
        {
            ApplyQuickKind(cell, key);
            return;
        }
        var variableMap = SelectedCollection is { } collection
            ? collection.Model.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal)
            : null;
        bool needWord = LadderCellEditViewModel.NeedsWordTarget(key, cell.IsOutput);
        // 位线圈（coil/set/rst）目标只允许 Y 区、寄存器操作线圈（mov/add/…）目标只允许 HR 区；
        // 原地址对新类型不再合法时改走对话框补地址
        bool bitMustBeCoil = LadderCellEditViewModel.IsBitCoilKey(key);
        bool wordMustBeHr = LadderCellEditViewModel.IsWordCoilKey(key, cell.IsOutput);
        // 边沿触点地址可留空（能流边沿）；其余类型地址须对新类型有效才能免对话框直接切换
        bool direct = cell.Target.Length == 0
            ? key is "re" or "fe"
            : LadderXml.TryValidateRef(cell.Target, needWord, variableMap, out _, out _, out _, bitMustBeCoil, wordMustBeHr)
                && (cell.Operand.Length == 0
                    || LadderXml.TryValidateRef(cell.Operand, true, variableMap, out _, out _, out _));
        if (!direct)
        {
            RequestEdit(cell, presetKind: key);
            return;
        }
        ApplyQuickKind(cell, key);
    }

    /// <summary>快速菜单即时变更的统一落库流程：摘除本列连线、回写单元格类型并持久化。
    /// 清除（空键）清空全部字段；取反仅清地址；其余类型保留现有目标（调用前已确认对新类型合法）。</summary>
    private void ApplyQuickKind(LadderCellViewModel cell, string kind)
    {
        RemoveWireColumn(cell);
        cell.Kind = kind;
        if (kind.Length == 0 || kind == "inv")
        {
            cell.Target = "";
        }
        if (kind.Length == 0)
        {
            cell.Operand = "";
            cell.CmpOp = "ge";
            cell.CmpValue = 0;
        }
        ApplyRung(cell.Rung);
        RefreshWires();
        RequestPersist();
    }

    /// <summary>连线列改选普通元件或清除：摘除本列连线并提示（其他列连线不受影响；
    /// 下方同列接入梯级的竖链断开由“启动/保存”前连通性校验兜底；线圈槽 Slot=-1 无连线）。</summary>
    private void RemoveWireColumn(LadderCellViewModel cell)
    {
        if (cell.Slot >= 0 && cell.Rung.Model.Wires[cell.Slot] != WireKind.None)
        {
            cell.Rung.Model.Wires[cell.Slot] = WireKind.None;
            _reporter.Report($"第 {cell.Slot + 1} 列连线已移除（下方同列接入线启动/保存时将检查连通性）");
        }
    }

    /// <summary>设置本梯级指定列的并联连线（分支/接入/接入并向下/直通）：该列清空为空格。
    /// 编辑过程不做连通性检查——接入列左侧断开区的元件/连线、上方无供电的竖链等由“启动/保存”前校验统一拦截。
    /// 同一梯级可多列并存（如某列接入、另一列再分支向下）。</summary>
    private void ApplyWire(LadderCellViewModel cell, string key)
    {
        WireKind kind = LadderCellEditViewModel.WireKindFromKey(key);
        LadderRungViewModel rung = cell.Rung;
        int slot = cell.Slot;
        rung.Model.Wires[slot] = kind;
        rung.Model.Contacts[slot] = null;
        cell.Kind = "";
        cell.Target = "";
        cell.CmpOp = "ge";
        cell.CmpValue = 0;
        cell.Operand = "";
        RefreshWires();
        RequestPersist();
    }

    /// <summary>把单元格 VM 状态写回核心模型（类型映射走 LadderKinds；对话框已校验，此处仅防御性兜底）。
    /// 目标/操作数支持 $变量名：按当前集合变量声明查表校验，模型中记 Variable 字段，真实地址由引擎启动时分配回写。</summary>
    private void ApplyRung(LadderRungViewModel rung)
    {
        var variableMap = SelectedCollection is { } collection
            ? collection.Model.Variables.ToDictionary(v => v.Name, StringComparer.Ordinal)
            : null;
        for (int s = 0; s < rung.Cells.Length; s++)
        {
            LadderCellViewModel cell = rung.Cells[s];
            if (!LadderKinds.TryParseContact(cell.Kind, out ContactKind kind) || kind == ContactKind.None)
            {
                rung.Model.Contacts[s] = null;
                continue;
            }
            if (kind == ContactKind.Inv)
            {
                rung.Model.Contacts[s] = new LadderContact(ContactKind.Inv, null);
                continue;
            }
            if (kind == ContactKind.Cmp)
            {
                if (LadderXml.TryParseOp(cell.CmpOp, out CmpOp op, out _)
                    && cell.CmpValue is >= 0 and <= 65535
                    && LadderXml.TryValidateRef(cell.Target, needWord: true, variableMap,
                        out string? cmpVariable, out TargetRef wordTarget, out _))
                {
                    rung.Model.Contacts[s] = cmpVariable is not null
                        ? new LadderContact(ContactKind.Cmp, null, op, cell.CmpValue, cmpVariable)
                        : new LadderContact(ContactKind.Cmp, wordTarget, op, cell.CmpValue);
                }
                else
                {
                    rung.Model.Contacts[s] = null;
                }
                continue;
            }
            if (kind is ContactKind.Re or ContactKind.Fe && cell.Target.Trim().Length == 0)
            {
                // 边沿触点地址留空：按能流边沿求值，无需位地址
                rung.Model.Contacts[s] = new LadderContact(kind, null);
                continue;
            }
            if (!LadderXml.TryValidateRef(cell.Target, needWord: false, variableMap,
                    out string? variable, out TargetRef target, out _))
            {
                rung.Model.Contacts[s] = null;
                continue;
            }
            rung.Model.Contacts[s] = variable is not null
                ? new LadderContact(kind, null, Variable: variable)
                : new LadderContact(kind, target);
        }
        if (!LadderKinds.TryParseCoil(rung.Output.Kind, out CoilKind coilKind) || coilKind == CoilKind.None)
        {
            rung.Model.Output = null;
            return;
        }
        if (coilKind.IsWordOp())
        {
            if (!LadderXml.TryValidateRef(rung.Output.Target, needWord: true, variableMap,
                    out string? destVariable, out TargetRef wordTarget, out _, wordMustBeHr: true))
            {
                rung.Model.Output = null;
                return;
            }
            if (rung.Output.Operand.Length > 0)
            {
                if (!LadderXml.TryValidateRef(rung.Output.Operand, needWord: true, variableMap,
                        out string? operandVariable, out TargetRef regOperand, out _))
                {
                    rung.Model.Output = null;
                    return;
                }
                rung.Model.Output = operandVariable is not null
                    ? new LadderCoil(coilKind, wordTarget, 0, null, destVariable, operandVariable)
                    : new LadderCoil(coilKind, wordTarget, 0, regOperand, destVariable);
                return;
            }
            rung.Model.Output = rung.Output.CmpValue is >= 0 and <= 65535
                ? new LadderCoil(coilKind, wordTarget, rung.Output.CmpValue, null, destVariable)
                : null;
            return;
        }
        if (!LadderXml.TryValidateRef(rung.Output.Target, needWord: false, variableMap,
                out string? bitVariable, out TargetRef bitTarget, out _, bitMustBeCoil: true))
        {
            rung.Model.Output = null;
            return;
        }
        rung.Model.Output = bitVariable is not null
            ? new LadderCoil(coilKind, default, 0, null, bitVariable)
            : new LadderCoil(coilKind, bitTarget);
    }
}
