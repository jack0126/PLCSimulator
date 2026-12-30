using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Ladder;

/// <summary>
/// 梯形图引擎：PeriodicTimer 后台线程按 50ms 周期扫描全部梯形图集合（读输入→算梯级→写输出），
/// 集合按列表顺序依次执行。扫描随主窗口"启动/停止"同步开关，共用 PlcDataStore，
/// Modbus 主站可实时观测写入结果。集合列表的增删只在引擎停止时进行（UI 层锁定），扫描线程直接读取。
/// </summary>
public sealed class LadderEngine
{
    /// <summary>扫描周期（ms）：PeriodicTimer 每 tick 扫描全部集合一遍。</summary>
    public const int TickMs = 50;

    private readonly PlcDataStore _store;
    private readonly IReadOnlyList<LadderProgram> _programs;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile LadderScanResult[][] _results = Array.Empty<LadderScanResult[]>();

    /// <summary>边沿触点的上一周期信号状态（按 全部集合梯级展平序号×触点槽）：0=未知（需重建基线）1=false 2=true，
    /// Start 或梯级停用时清零为未知，首次观察只建基线不导通，避免启动/再启用产生伪边沿。</summary>
    private byte[]? _edgePrev;

    /// <summary>单次扫描耗时统计（仅扫描线程写入，UI 轮询读取；微秒存 int 保证原子读取）。</summary>
    private readonly System.Diagnostics.Stopwatch _scanWatch = new();
    private volatile int _lastScanUs;
    private volatile int _avgScanUs;
    private volatile int _scanCount;

    /// <summary>注入数据区与参与扫描的集合列表（列表与 UI 层共享，增删仅在引擎停止时进行）。</summary>
    public LadderEngine(PlcDataStore store, IReadOnlyList<LadderProgram> programs)
    {
        _store = store;
        _programs = programs;
    }

    /// <summary>单程序便捷构造（测试与单集合场景）。</summary>
    public LadderEngine(PlcDataStore store, LadderProgram program)
        : this(store, new[] { program })
    {
    }

    /// <summary>扫描循环是否在运行（随主窗口“启动/停止”联动）。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>梯级执行异常：引擎已自动停用该梯级，参数为 集合序号、梯级序号、异常，供 UI 提示而非静默停摆。</summary>
    public event Action<int, int, Exception>? RungFaulted;

    /// <summary>运行期间任一集合的线圈输出地址锁定，UI 手动编辑给出提示而非静默覆盖。</summary>
    public bool IsLocked(DataArea area, int address)
    {
        if (!IsRunning)
        {
            return false;
        }
        foreach (var program in _programs)
        {
            foreach (var rung in program.Rungs)
            {
                if (rung.Enabled && rung.Output is { } output
                    && output.Kind != CoilKind.None // 占位输出不写值：其 Target 默认 (Coil,0)，不排除会误锁 OUT00
                    && output.Target.Area == area && output.Target.Address == address)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>最近一次扫描的导通快照：外层按集合、内层按梯级（未运行时为空数组）。</summary>
    public LadderScanResult[][] SnapshotResults() => _results;

    /// <summary>已完成的扫描次数（Start 时清零）。</summary>
    public int ScanCount => _scanCount;

    /// <summary>最近一次扫描实测耗时（ms，未扫描过为 0）。</summary>
    public double LastScanMs => _lastScanUs / 1000.0;

    /// <summary>历次扫描平均耗时（ms，未扫描过为 0）。</summary>
    public double AvgScanMs => _avgScanUs / 1000.0;

    /// <summary>启动扫描：先做连通性校验（<see cref="LadderConnectivity"/>；<paramref name="connectivityPrechecked"/>
    /// 为 true 时信任调用方刚做过同样校验、跳过重复执行），存在连不通的路线时取消启动——
    /// 不改动任何梯级状态、不进入运行，错误列表原样返回（调用方按 <see cref="IsRunning"/> 判断是否启动成功）；
    /// 通过后为全部集合的自定义变量分配真实地址并解析梯级中的 $引用（错误以文本返回，
    /// 引用无法解析的梯级自动停用），随后边沿记忆置为未知、耗时统计清零并开后台循环任务；已运行时为空操作。</summary>
    public List<string> Start(bool connectivityPrechecked = false)
    {
        var errors = new List<string>();
        if (IsRunning)
        {
            return errors;
        }
        if (!connectivityPrechecked)
        {
            foreach (LadderProgram program in _programs)
            {
                errors.AddRange(LadderConnectivity.Validate(program));
            }
            if (errors.Count > 0)
            {
                return errors; // 连不通的路线：取消启动
            }
        }
        errors.AddRange(AllocateVariables());
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token; // 循环任务捕获令牌快照：StopAsync 紧随 Start 时可能先把 _cts 置空，lambda 再读字段会 NRE
        _edgePrev = null; // 重新启动时边沿记忆置为未知，首个周期按当前信号建立基线，不产生伪边沿
        _lastScanUs = 0;
        _avgScanUs = 0;
        _scanCount = 0; // 耗时统计随启动清零
        IsRunning = true;
        _loop = Task.Run(() => LoopAsync(ct));
        return errors;
    }

    /// <summary>变量地址分配与 $引用解析（仅启动时调用）：
    /// 对 X/Y/IR/HR 四区各自维护一个计数器，从 0xF000 起按 集合列表顺序 → 声明顺序 全局依次分配；
    /// 随后将各梯级触点/线圈的 $变量引用回写为真实地址，未声明/类型不匹配的引用所在梯级自动停用并报错。</summary>
    private List<string> AllocateVariables()
    {
        var errors = new List<string>();
        int[] counters = [LadderVariableName.BaseAddress, LadderVariableName.BaseAddress,
            LadderVariableName.BaseAddress, LadderVariableName.BaseAddress];
        foreach (LadderProgram program in _programs)
        {
            var map = new Dictionary<string, LadderVariable>(StringComparer.Ordinal);
            foreach (LadderVariable variable in program.Variables)
            {
                if (!LadderVariableName.TryNormalizeDeclaration(variable.Name, out string name))
                {
                    errors.Add($"集合「{program.Name}」变量 \"{variable.Name}\" 名称无效（应以字母开头，仅字母与数字），已跳过");
                    continue;
                }
                variable.Name = name;
                if (map.ContainsKey(name))
                {
                    errors.Add($"集合「{program.Name}」变量 {name} 重复声明，已跳过");
                    continue;
                }
                int area = (int)variable.Area;
                if (counters[area] > LadderVariableName.SegmentEnd)
                {
                    errors.Add($"集合「{program.Name}」变量 {name} 无可分配地址（0xF000~0xFFFF 段已用尽），已跳过");
                    continue;
                }
                variable.Address = counters[area]++;
                map[name] = variable;
            }
            for (int i = 0; i < program.Rungs.Count; i++)
            {
                LadderRung rung = program.Rungs[i];
                bool TryResolve(string? name, bool needWord, bool bitMustBeCoil, bool wordMustBeHr, out TargetRef target, out string error)
                {
                    target = default;
                    error = "";
                    if (name is null)
                    {
                        return true; // 非变量引用，由既有地址校验负责
                    }
                    // 引用写作 $名，声明名为裸名（容忍模型中残留的 $ 前缀写法）
                    string key = name.StartsWith('$') ? name[1..] : name;
                    if (!map.TryGetValue(key, out LadderVariable? variable))
                    {
                        error = $"变量 {name} 未在集合中声明";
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
                    target = new TargetRef(variable.ToDataArea(), variable.Address);
                    return true;
                }
                for (int s = 0; s < rung.Contacts.Length; s++)
                {
                    if (rung.Contacts[s] is not { } contact || contact.Variable is null)
                    {
                        continue;
                    }
                    if (TryResolve(contact.Variable, needWord: contact.Kind == ContactKind.Cmp, bitMustBeCoil: false, wordMustBeHr: false, out TargetRef target, out string contactError))
                    {
                        rung.Contacts[s] = contact with { Target = target };
                    }
                    else
                    {
                        rung.Enabled = false;
                        errors.Add($"集合「{program.Name}」梯级{i + 1}：{contactError}，梯级已自动停用");
                    }
                }
                if (rung.Output is { } output && output.Kind != CoilKind.None)
                {
                    var resolved = output;
                    if (output.Variable is not null)
                    {
                        if (TryResolve(output.Variable, needWord: output.Kind.IsWordOp(), bitMustBeCoil: !output.Kind.IsWordOp(), wordMustBeHr: output.Kind.IsWordOp(), out TargetRef target, out string targetError))
                        {
                            resolved = resolved with { Target = target };
                        }
                        else
                        {
                            rung.Enabled = false;
                            errors.Add($"集合「{program.Name}」梯级{i + 1}：{targetError}，梯级已自动停用");
                        }
                    }
                    if (rung.Enabled && output.OperandVariable is not null)
                    {
                        if (TryResolve(output.OperandVariable, needWord: true, bitMustBeCoil: false, wordMustBeHr: false, out TargetRef operand, out string operandError))
                        {
                            resolved = resolved with { RegisterOperand = operand };
                        }
                        else
                        {
                            rung.Enabled = false;
                            errors.Add($"集合「{program.Name}」梯级{i + 1}：{operandError}，梯级已自动停用");
                        }
                    }
                    rung.Output = resolved;
                }
            }
        }
        return errors;
    }

    /// <summary>停止扫描：取消并等待循环任务退出、清空导通快照；未运行时为空操作。</summary>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        CancellationTokenSource? cts = _cts;
        Task? loop = _loop;
        _cts = null;
        _loop = null;
        cts?.Cancel();
        if (loop is not null)
        {
            try
            {
                await loop;
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
            cts?.Dispose();
        }
        _results = Array.Empty<LadderScanResult[]>();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(TickMs));
        while (await timer.WaitForNextTickAsync(ct))
        {
            Scan();
        }
    }

    /// <summary>全部集合各扫描一遍并更新导通快照。运行中集合/梯级结构由 UI 层锁定编辑，此处直接遍历。</summary>
    private void Scan()
    {
        _scanWatch.Restart();
        int programCount = _programs.Count;
        var results = new LadderScanResult[programCount][];
        int totalRungs = 0;
        for (int pi = 0; pi < programCount; pi++)
        {
            totalRungs += _programs[pi].Rungs.Count;
        }
        int edgeSlots = totalRungs * LadderRung.ContactSlots;
        if (_edgePrev is null || _edgePrev.Length != edgeSlots)
        {
            _edgePrev = new byte[edgeSlots]; // 首次启动/集合或梯级增删：全部槽位置为未知
        }
        int rungBase = 0;
        for (int pi = 0; pi < programCount; pi++)
        {
            List<LadderRung> rungs = _programs[pi].Rungs;
            var programResults = new LadderScanResult[rungs.Count];
            // 并联连线竖线状态（按列）：wireActive=上方同列链是否连续，wirePower=竖线当前携带的能流
            var wireActive = new bool[LadderRung.ContactSlots];
            var wirePower = new bool[LadderRung.ContactSlots];
            for (int i = 0; i < rungs.Count; i++)
            {
                LadderRung rung = rungs[i];
                int edgeBase = (rungBase + i) * LadderRung.ContactSlots;
                var slotLit = new bool[LadderRung.ContactSlots];
                bool power = false;
                var wireLit = new bool[LadderRung.ContactSlots];
                var wireOut = new bool[LadderRung.ContactSlots];
                if (rung.Enabled)
                {
                    try
                    {
                        power = EvaluateRung(rung, slotLit, _edgePrev, edgeBase, wireActive, wirePower, wireOut);
                    }
                    catch (Exception ex)
                    {
                        // 单个梯级故障只停用该梯级，不终止整个扫描循环
                        rung.Enabled = false;
                        slotLit = new bool[LadderRung.ContactSlots];
                        RungFaulted?.Invoke(pi, i, ex);
                    }
                }
                else
                {
                    // 停用梯级（含故障自动停用）的边沿记忆置为未知：
                    // 跳过期间信号变化不可见，再启用后首周期只重建基线，避免伪边沿/漏边沿
                    Array.Clear(_edgePrev, edgeBase, LadderRung.ContactSlots);
                }
                if (!rung.Enabled)
                {
                    Array.Clear(wireOut); // 停用/故障梯级不取能：分支列下方竖线失电
                }
                // 按列推进竖链：分支取本梯级该列能流向下；接入并向下直通；接入终止；无连线列断链
                for (int c = 0; c < LadderRung.ContactSlots; c++)
                {
                    switch (rung.Wires[c])
                    {
                        case WireKind.Branch:
                            wirePower[c] = wireOut[c];
                            wireActive[c] = true;
                            wireLit[c] = wireOut[c];
                            break;
                        case WireKind.SinkThru:
                        case WireKind.Thru:
                            wireLit[c] = wireActive[c] && wirePower[c]; // 竖线穿过本格向下延续：携带值不变（两者左右能流差异在梯级求值阶段处理）
                            break;
                        case WireKind.Sink:
                            wireLit[c] = wireActive[c] && wirePower[c];
                            wireActive[c] = false; // ┗ 无向下线头：链在此终止
                            break;
                        default:
                            wireActive[c] = false;
                            break;
                    }
                }
                programResults[i] = new LadderScanResult { SlotLit = slotLit, OutputLit = power, WireLit = wireLit };
            }
            results[pi] = programResults;
            rungBase += rungs.Count;
        }
        _results = results;
        _scanWatch.Stop();
        int us = (int)Math.Round(_scanWatch.Elapsed.TotalMilliseconds * 1000);
        _scanCount++;
        _lastScanUs = us;
        _avgScanUs = (int)((_avgScanUs * (long)(_scanCount - 1) + us) / _scanCount); // 累计平均，仅扫描线程写入
    }

    /// <summary>求值一个梯级：串联触点能流 + 线圈写入，同时填充 UI 导通显示。
    /// edgePrev/edgeBase 提供该梯级各触点槽的边沿记忆。
    /// 梯级含接入列（Sink/SinkThru）时：最左接入列左侧槽位与左母线通路断开，接入列能流由上方竖线
    /// （wireActive/wirePower）注入；分支列（Branch）把该格当前能流经 wireOut 带回，供竖线向下传递；
    /// 直通列（Thru）仅延续竖线，断开本梯级左右串联路径（其右侧元件须再有接入列从上方注入才能得电）。
    /// 同一梯级可并存多列连线，各列独立。</summary>
    private bool EvaluateRung(LadderRung rung, bool[] slotLit, byte[] edgePrev, int edgeBase, bool[] wireActive, bool[] wirePower, bool[] wireOut)
    {
        bool power = true;
        Array.Clear(wireOut);
        WireKind[] wires = rung.Wires;
        int firstSink = rung.FirstSinkColumn();
        for (int s = 0; s < rung.Contacts.Length; s++)
        {
            if (firstSink >= 0 && s < firstSink)
            {
                // 最左接入列左侧：通路被竖线断开，元件不带电；边沿记忆置为未知（解除连线后可重建基线）
                slotLit[s] = false;
                edgePrev[edgeBase + s] = 0;
                continue;
            }
            if (wires[s] is WireKind.Sink or WireKind.SinkThru)
            {
                power = wireActive[s] && wirePower[s]; // 接入列：能流改由上方竖线注入（空列已由启动校验保证）
                slotLit[s] = power;
                continue;
            }
            if (wires[s] == WireKind.Thru)
            {
                power = false; // 直通列：竖线仅上下连通，本梯级左右串联路径在此断开（接入列从上方重新注入）
                slotLit[s] = false;
                continue;
            }
            if (rung.Contacts[s] is not { } contact || contact.Kind == ContactKind.None)
            {
                slotLit[s] = power; // 空槽直通
                if (wires[s] == WireKind.Branch)
                {
                    wireOut[s] = power; // 分支列：竖线在连线格处取能流
                }
                continue;
            }
            if (contact.Kind == ContactKind.Inv)
            {
                power = !power; // 取反触点：反转此处能流，无地址
                slotLit[s] = power;
                continue;
            }
            if (contact.Kind == ContactKind.Or)
            {
                // 逻辑或触点：上游能流与该位地址逻辑或，任一为真即导通
                power |= ReadBit(contact.Target!.Value);
                slotLit[s] = power;
                continue;
            }
            if (contact.Kind is ContactKind.Re or ContactKind.Fe)
            {
                // 边沿触点：跟踪信号自身跳变（与上游能流无关），跳变仅一个扫描周期导通；
                // 地址留空（Target=null）时跟踪本触点上游能流的跳变；
                // state=0（未知，如启动/梯级再启用后首次观察）只建立基线不导通，避免伪边沿
                bool current = contact.Target is { } target ? ReadBit(target) : power;
                ref byte state = ref edgePrev[edgeBase + s];
                bool edgePass = state != 0 && (contact.Kind == ContactKind.Re
                    ? current && state == 1
                    : !current && state == 2);
                state = (byte)(current ? 2 : 1);
                if (contact.Target is null)
                {
                    // 能流边沿：下降沿时上游能流已断开，脉冲须主动输出一个扫描周期而非与上游相与
                    slotLit[s] = edgePass;
                    power = edgePass;
                    continue;
                }
                slotLit[s] = power && edgePass;
                power &= edgePass;
                continue;
            }
            bool pass = contact.Kind switch
            {
                ContactKind.No => ReadBit(contact.Target!.Value),
                ContactKind.Nc => !ReadBit(contact.Target!.Value),
                _ => CompareWord(contact),
            };
            slotLit[s] = power && pass;
            power &= pass;
        }
        if (rung.Output is { } output && output.Kind != CoilKind.None)
        {
            switch (output.Kind)
            {
                case CoilKind.Coil:
                    WriteBit(output.Target, power);
                    break;
                case CoilKind.Set:
                    if (power)
                    {
                        WriteBit(output.Target, true);
                    }
                    break;
                case CoilKind.Reset:
                    if (power)
                    {
                        WriteBit(output.Target, false);
                    }
                    break;
                default:
                    if (output.Kind.IsWordOp() && power)
                    {
                        ExecuteArith(output);
                    }
                    break;
            }
        }
        return power;
    }

    /// <summary>寄存器操作线圈：赋值 dest = 操作数；其余 dest = dest op 操作数，
    /// 结果按 16 位无符号回绕（含减法下溢）；除/模零跳过本周期。</summary>
    private void ExecuteArith(LadderCoil coil)
    {
        int dest = ReadWord(coil.Target);
        int operand = coil.RegisterOperand is { } reg ? ReadWord(reg) : coil.ConstOperand;
        if (operand == 0 && coil.Kind is CoilKind.Div or CoilKind.Mod)
        {
            return; // 除/模零：跳过本次运算，不停用梯级
        }
        int result = coil.Kind switch
        {
            CoilKind.Mov => operand,
            CoilKind.Add => dest + operand,
            CoilKind.Sub => dest - operand,
            CoilKind.Mul => dest * operand,
            CoilKind.Div => dest / operand,
            CoilKind.Mod => dest % operand,
            CoilKind.And => dest & operand,
            CoilKind.Or => dest | operand,
            CoilKind.Xor => dest ^ operand,
            _ => throw new InvalidOperationException($"不是寄存器操作线圈：{coil.Kind}"),
        };
        WriteWord(coil.Target, (ushort)(result & 0xFFFF));
    }

    private int ReadWord(TargetRef target) => target.Area switch
    {
        DataArea.InputRegister => _store.ReadInputRegisters(target.Address, 1)[0],
        DataArea.HoldingRegister => _store.ReadHoldingRegisters(target.Address, 1)[0],
        _ => throw new InvalidOperationException($"比较/运算元件操作数只支持寄存器区（IR/HR），当前 {target}"),
    };

    /// <summary>寄存器操作线圈（含赋值）只允许写保持寄存器区 HR；IR 仅可作为读取操作数（模型外状态如手改 XML 绕过校验时抛异常）。</summary>
    private void WriteWord(TargetRef target, ushort value)
    {
        switch (target.Area)
        {
            case DataArea.HoldingRegister:
                _store.WriteRegister(target.Address, value);
                break;
            default:
                throw new InvalidOperationException($"赋值/运算线圈目标只支持保持寄存器区（HR），当前 {target}");
        }
    }

    /// <summary>比较元件：读取寄存器区（IR/HR）当前值与常量比较。</summary>
    private bool CompareWord(LadderContact contact)
    {
        int value = ReadWord(contact.Target!.Value);
        // 显式转 int 比较：ushort.CompareTo(int) 会误选 CompareTo(object) 抛异常
        int cmp = ((int)value).CompareTo(contact.CompareValue);
        return contact.Op switch
        {
            CmpOp.Eq => cmp == 0,
            CmpOp.Ne => cmp != 0,
            CmpOp.Gt => cmp > 0,
            CmpOp.Lt => cmp < 0,
            CmpOp.Ge => cmp >= 0,
            CmpOp.Le => cmp <= 0,
            _ => false,
        };
    }

    private bool ReadBit(TargetRef target) => target.Area switch
    {
        DataArea.Coil => _store.ReadCoils(target.Address, 1)[0],
        DataArea.DiscreteInput => _store.ReadDiscreteInputs(target.Address, 1)[0],
        _ => throw new InvalidOperationException($"梯形图元件只支持位区（X=di / Y=coil），当前 {target}"),
    };

    /// <summary>位线圈（coil/set/rst）只允许写线圈区 Y；X 区仅可读取，作为输出目标属模型外状态（如手改 XML 绕过校验）。</summary>
    private void WriteBit(TargetRef target, bool value)
    {
        switch (target.Area)
        {
            case DataArea.Coil:
                _store.WriteCoil(target.Address, value);
                break;
            default:
                throw new InvalidOperationException($"线圈/置位/复位输出只支持线圈区（Y），当前 {target}");
        }
    }
}
