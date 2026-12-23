namespace PLCSimulator.Core.Ladder;

/// <summary>
/// 梯形图连通性校验：检查是否存在连不通的路线（元件/分支/末端线圈落在最左接入线左侧或直通线右侧
/// 的断开区、连线列撞上元件、接入/直通列上方竖链断开、向下连线末端悬空无接入梯级接收、
/// 接入线水平能流被直通断开或被后续接入覆盖且其间无分支向下取能而未接输出点、
/// 元件结果被右侧直通/接入切断作废、梯级有元件但末端无线圈接收）。编辑过程（放置、
/// 拖动元件与连线）不做本校验，统一在“启动”与“保存”前执行，有任何错误即取消操作并逐条给出原因。
/// 逻辑或/能流取反触点不依赖上游能流即可自行产生能流，不受直通断开区限制（与引擎求值一致）。</summary>
public static class LadderConnectivity
{
    /// <summary>切断/覆盖水平能流的连线：直通断开左右路径，接入/接入并向下以上方注入覆盖能流。</summary>
    private static bool CutsHorizontal(WireKind kind) =>
        kind is WireKind.Thru or WireKind.Sink or WireKind.SinkThru;

    /// <summary>向下延续竖链、线头须被下一梯级同列接收的连线（分支/直通/接入并向下）。</summary>
    private static bool ContinuesDown(WireKind kind) =>
        kind is WireKind.Branch or WireKind.Thru or WireKind.SinkThru;

    /// <summary>不依赖上游能流即可自行产生/反转能流的触点（逻辑或/能流取反）。</summary>
    private static bool RegeneratesPower(LadderContact contact) =>
        contact.Kind is ContactKind.Or or ContactKind.Inv;

    /// <summary>自 from 列向右扫描影响水平能流的首个连线事件：先遇切断/覆盖列返回其列号，
    /// 先遇分支（向下取能另路落地）或全程无连线事件均返回 -1（未接向输出点之外的合法情形）。</summary>
    private static int ScanCutRight(WireKind[] wires, int from)
    {
        for (int m = from; m < wires.Length; m++)
        {
            if (wires[m] == WireKind.Branch)
            {
                return -1; // 分支向下取能另路落地，水平扫描到此为止
            }
            if (CutsHorizontal(wires[m]))
            {
                return m;
            }
        }
        return -1;
    }

    /// <summary>校验单个集合，返回错误文本列表（空 = 全部路线连通）。连线竖链校验与梯级启用状态无关
    /// （停用梯级的连线仍承载竖链向下供电）；断开区元件与末端接收检查只针对启用梯级（停用梯级不参与扫描）。</summary>
    public static List<string> Validate(LadderProgram program)
    {
        var errors = new List<string>();
        var chain = new bool[LadderRung.ContactSlots]; // 上一梯级各列是否向下供电（竖链是否连续）
        for (int i = 0; i < program.Rungs.Count; i++)
        {
            LadderRung rung = program.Rungs[i];
            int firstSink = rung.FirstSinkColumn();
            int lastThru = -1; // 最近直通列：其右侧左右路径断开，直到下一接入列从上方重新供电或或/取反触点自行注能
            var deadContact = new bool[LadderRung.ContactSlots]; // 已按断开区报出的元件列（可达性检查不重复报）
            bool invalid = false;
            for (int c = 0; c < chain.Length; c++)
            {
                WireKind kind = rung.Wires[c];
                bool hasContact = rung.Contacts[c] is { } contact && contact.Kind != ContactKind.None;
                if (kind != WireKind.None && hasContact)
                {
                    errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列连线必须为空槽（该列连线上放了元件）");
                    invalid = true;
                }
                else if (kind is WireKind.Sink or WireKind.SinkThru or WireKind.Thru && !chain[c])
                {
                    errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列连线上方没有供电连线（竖链断开）");
                    invalid = true;
                }
                // 向下延续的连线（分支/直通/接入并向下）的线头必须被下一梯级同列的接收型连线（直通/接入/
                // 接入并向下）承接：竖链末端悬空没有接入梯级接收时，能流无处可去（接入梯级须有线圈，
                // 由末端接收检查保证）
                if (ContinuesDown(kind) && !(i + 1 < program.Rungs.Count
                        && CutsHorizontal(program.Rungs[i + 1].Wires[c])))
                {
                    errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列连线向下悬空，末端没有接入梯级接收");
                }
                // 直通列断开左右路径：其右侧（下一接入列或自行注能元件之前）的元件/分支与左母线通路断开，永不得电
                if (rung.Enabled && lastThru >= 0)
                {
                    if (hasContact)
                    {
                        if (rung.Contacts[c] is not { } thisContact || !RegeneratesPower(thisContact))
                        {
                            errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列元件位于第 {lastThru + 1} 列直通连线右侧，左右路径断开，不会得电");
                            deadContact[c] = true;
                        }
                    }
                    else if (kind == WireKind.Branch)
                    {
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列分支连线位于第 {lastThru + 1} 列直通连线右侧，永不得电");
                    }
                }
                // 最左接入列左侧与左母线通路断开：其中的元件/分支永不得电（直通列是独立竖线，不受此限）
                else if (rung.Enabled && firstSink >= 0 && c < firstSink)
                {
                    if (hasContact)
                    {
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列元件位于第 {firstSink + 1} 列接入线左侧的断开区，与左母线不连通，不会得电");
                        deadContact[c] = true;
                    }
                    else if (kind == WireKind.Branch)
                    {
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列分支连线位于第 {firstSink + 1} 列接入线左侧的断开区，永不得电");
                    }
                }
                // 更新左右断点：直通列断开串联路径，接入列从上方取电、或/取反触点自行注能均恢复通路
                if (kind == WireKind.Thru)
                {
                    lastThru = c;
                }
                else if (kind is WireKind.Sink or WireKind.SinkThru
                    || rung.Contacts[c] is { } regen && RegeneratesPower(regen))
                {
                    lastThru = -1;
                }
            }
            // 接入/接入并向下的水平能流必须真正接向输出点：要么直达末端线圈（右侧无切断/覆盖列），
            // 要么经其右侧分支向下取能的竖链落地；若中途被直通列断开或被后续接入列覆盖，
            // 其间触点串入的结果也随之作废，该列竖链末端实际没有接输出点
            if (rung.Enabled && !invalid)
            {
                for (int c = 0; c < rung.Wires.Length; c++)
                {
                    if (rung.Wires[c] is not (WireKind.Sink or WireKind.SinkThru))
                    {
                        continue;
                    }
                    int stop = ScanCutRight(rung.Wires, c + 1);
                    if (stop >= 0)
                    {
                        string cause = rung.Wires[stop] == WireKind.Thru
                            ? $"被第 {stop + 1} 列直通连线断开"
                            : $"被第 {stop + 1} 列接入连线覆盖";
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {c + 1} 列接入线的能流未接向末端线圈（{cause}，其间无分支向下取能），末端没有接输出点");
                    }
                }
            }
            // 元件结果必须能走到输出点（末端线圈或其右侧分支）：右侧首个连线事件为直通/接入（切断或覆盖）
            // 时串入的结果作废（断开区元件已由上方规则报出，不重复；无末端线圈由末端接收检查负责）
            if (rung.Enabled && !invalid && rung.Output is { Kind: not CoilKind.None })
            {
                for (int m = 0; m < rung.Wires.Length; m++)
                {
                    if (rung.Contacts[m] is not { } cm || cm.Kind == ContactKind.None || deadContact[m])
                    {
                        continue;
                    }
                    int cut = ScanCutRight(rung.Wires, m + 1);
                    if (cut >= 0)
                    {
                        string cause = rung.Wires[cut] == WireKind.Thru ? "直通连线切断" : "接入连线覆盖";
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：第 {m + 1} 列元件的结果无法到达输出点（被第 {cut + 1} 列{cause}）");
                    }
                }
            }
            // 末端接收检查：触点或接入取电使本梯级携带能流，末端却没有线圈接收即走不通；
            // 全空梯级（直通）与仅承载竖线的梯级（只有分支/直通列）无自身能流去向，不受此限
            if (rung.Enabled && rung.Output is not { Kind: not CoilKind.None })
            {
                bool carriesPower = Array.Exists(rung.Contacts,
                        static slot => slot is { } contact && contact.Kind != ContactKind.None)
                    || Array.Exists(rung.Wires, static w => w is WireKind.Sink or WireKind.SinkThru);
                if (carriesPower)
                {
                    errors.Add($"集合「{program.Name}」梯级{i + 1}：末端没有线圈接收输出，能流走不通");
                }
            }
            // 末端线圈位于直通列右侧（且其右侧无接入列或或/取反触点重新注能）时，左右路径断开，线圈永不得电
            else if (!invalid && rung.Enabled && lastThru >= 0 && rung.Output is { Kind: not CoilKind.None })
            {
                errors.Add($"集合「{program.Name}」梯级{i + 1}：末端线圈位于第 {lastThru + 1} 列直通连线右侧，左右路径断开，不会得电");
            }
            if (invalid)
            {
                Array.Clear(chain); // 连线违规梯级向下供电终止：下方同列接入随之悬挂，一并报出
                continue;
            }
            // 本梯级各列是否向下方继续供电：分支/接入并向下/直通延续竖链，接入终止竖链
            for (int c = 0; c < chain.Length; c++)
            {
                chain[c] = ContinuesDown(rung.Wires[c]);
            }
        }
        return errors;
    }
}
