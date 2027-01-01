using System.Diagnostics;
using MoonSharp.Interpreter;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Scripting;

/// <summary>
/// Lua 脚本引擎：每个启用脚本在独立后台线程中拉起并顺序执行，脚本的执行节奏完全由脚本自身决定
/// （循环 + wait_ms）——wait_ms 直接阻塞当前脚本线程（等价 Thread.Sleep，引擎停止时打断），一个脚本的
/// 等待不影响其他脚本。未使用 循环 + wait_ms 的顺序脚本主体执行一遍即结束（线程退出），但虚拟机与
/// 订阅不清理——subscribe_port 回调继续由写入者线程驱动，直到停止引擎或取消勾选该脚本才清理；
/// 端口变化的响应只经 subscribe_port 回调触发：PlcDataStore 写入口在值变化时同步触发 PortChanged 事件
/// （写同值不触发，数据锁外执行），引擎按 区+地址 匹配订阅并立即回调——变化响应即时（写入方线程内），
/// 回调与该脚本的执行经每脚本 Gate 互斥（MoonSharp Script 非线程安全），回调应轻量
/// （回调内再调 wait_ms 会阻塞写入方线程）。
/// 脚本地址均为 0 基（与四区表格一致）。数据访问仅 2 个函数（type：ci=0 线圈 / di=1 离散输入 / ir=3
/// 输入寄存器 / hr=4 保持寄存器）：
/// read_port(type, addr) —— 位区返回 bool，寄存器区返回数值；
/// write_port(type, addr, value) —— ci/di 写 bool（数值按非零为真），ir/hr 写 0~65535 数值（越界截断）；
/// di/ir 写为模拟传感器侧入口（主站协议不可写该区）。
/// 订阅：subscribe_port(type, addr, fn) / unsubscribe_port(type, addr)，type 同上（ci=0/di=1/ir=3/hr=4），
/// fn 为回调函数，签名 fn(type, addr, value)：值变化时触发，type 为区号、addr 为地址、value 为新值
/// （位区 bool、寄存器区数值）；脚本主体执行完毕不清理
/// 订阅与虚拟机（回调仍生效），仅在取消勾选、故障停用或引擎停止时一并清理；运行期勾选/取消勾选脚本
/// 即时生效（引擎拉起/打断对应线程）。
/// 共享状态经锁保护（脚本线程 / 写入者线程 / 启停线程并发）；_subLock 与脚本 Gate 从不嵌套持有
/// （匹配订阅先取快照再持 Gate 回调），避免锁序死锁；引擎级 _callbackLock 串行化全部订阅回调的执行，
/// 防止跨脚本回调链交叉持有不同脚本的 Gate 形成 AB-BA 死锁（代价：回调内 wait_ms 期间暂停其他脚本的
/// 回调派发，回调应轻量）。
/// 沙箱边界：按白名单掩码组装核心库（仅 basic/string/math/table/bit32/错误处理/元表/JSON），
/// 不加载 io/os/require/load 模块、未注册任何 CLR 互操作对象——脚本无文件、网络、系统访问能力。
/// 已知取舍：无死循环防护——不含 wait_ms 的死循环脚本线程无法被停止（.NET 不能终止线程），持续到
/// 进程退出（IsBackground 后台线程），期间占用一个线程且写入数据区持续生效；引擎重启该脚本时使用新
/// Script 实例与残留线程互不冲突。
/// 脚本 print 输出经 LogEmitted 进入脚本控制台；运行错误或语法错误经 ScriptFaulted 上报并停用该脚本，
/// 不影响其余脚本。
/// </summary>
public sealed class LuaScriptEngine
{
    /// <summary>沙箱白名单：HardSandbox 基础包（basic/string/math/table/bit32/常量/表迭代器）
    /// 另加错误处理（pcall）、元表（面向对象写法）、JSON（结构化数据）；
    /// 不含 IO/OS/LoadMethods/Dynamic——脚本无文件、网络、系统、动态求值访问能力。</summary>
    private const CoreModules SandboxModules =
        CoreModules.Preset_HardSandbox | CoreModules.ErrorHandling
        | CoreModules.Metatables | CoreModules.Json;

    private readonly PlcDataStore _store;
    private readonly IReadOnlyList<LuaScript> _scripts;
    private readonly List<Runtime> _runtimes = new();
    private readonly List<Subscription> _subscriptions = new();
    private readonly object _subLock = new();
    /// <summary>引擎级回调串行锁：任一时刻仅一个线程执行订阅回调（含嵌套写触发的回调链），使跨脚本
    /// 回调链无法交叉持有不同脚本的 Gate，杜绝 AB-BA 死锁。锁序：_callbackLock → 脚本 Gate（从不反向）。</summary>
    private readonly object _callbackLock = new();
    private CancellationTokenSource? _cts;

    /// <summary>注入数据区与参与执行的脚本列表（列表与 UI 层共享，增删仅在引擎停止时进行）。
    /// 数据区 PortChanged 事件在 Start/Stop 时挂接/退订：停止后写端口不再进入事件处理。</summary>
    public LuaScriptEngine(PlcDataStore store, IReadOnlyList<LuaScript> scripts)
    {
        _store = store;
        _scripts = scripts;
    }

    /// <summary>引擎是否在运行（随主窗口"启动/停止"联动；运行期脚本线程活跃，订阅回调由写事件直接驱动）。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>脚本故障：引擎已自动停用该脚本，参数为 脚本序号、脚本名、异常，供 UI 提示而非静默停摆。</summary>
    public event Action<int, string, Exception>? ScriptFaulted;

    /// <summary>脚本文本输出（print）：参数为 脚本序号、脚本名、消息文本（多线程并发触发，处理器需线程安全）。</summary>
    public event Action<int, string, string>? LogEmitted;

    /// <summary>启动引擎：为全部启用脚本各拉起一个执行线程（语法错误→上报并停用该脚本，
    /// 不阻断其余脚本）；已运行时为空操作。订阅回调由数据区写事件直接驱动，无独立检测线程。</summary>
    public void Start()
    {
        if (IsRunning)
        {
            return;
        }
        _cts = new CancellationTokenSource();
        IsRunning = true;
        _store.PortChanged += OnPortChanged; // 运行期才挂接事件：停止后写端口零开销
        lock (_subLock)
        {
            _subscriptions.Clear(); // 订阅随上次运行清空：订阅在脚本运行期建立，重启后由脚本重新订阅
        }
        for (int i = 0; i < _scripts.Count; i++)
        {
            var runtime = new Runtime { Index = i, Script = _scripts[i] };
            _runtimes.Add(runtime);
            if (_scripts[i].Enabled && _scripts[i].Code.Length > 0)
            {
                StartThread(runtime);
            }
        }
    }

    /// <summary>停止引擎：取消全部脚本线程（wait_ms 等待被打断），等待脚本线程退出
    /// （无 wait_ms 的死循环线程无法终止，限时后放弃，随进程退出回收）；未运行时为空操作。</summary>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }
        IsRunning = false;
        CancellationTokenSource? cts = _cts;
        _cts = null;
        cts?.Cancel();
        List<Runtime> runtimes;
        lock (_subLock)
        {
            _subscriptions.Clear();
            runtimes = [.. _runtimes];
        }
        foreach (Runtime runtime in runtimes)
        {
            runtime.Cts?.Cancel();
        }
        await Task.Run(() =>
        {
            foreach (Runtime runtime in runtimes)
            {
                runtime.Thread?.Join(300); // 常规脚本（wait_ms 打断后）立即退出；死循环线程超时放弃
            }
        });
        foreach (Runtime runtime in runtimes)
        {
            runtime.Cts?.Dispose(); // 线程已退出/放弃，释放取消源（运行期通过 Token 结构副本读取，退订前回调不会触碰已释放的 CTS）
            runtime.Cts = null;
            runtime.Lua = null; // 停止引擎：清理虚拟机
        }
        _store.PortChanged -= OnPortChanged; // 与 Start 对称退订
        _runtimes.Clear(); // 运行态随本次运行作废：避免重启后残留旧 Runtime（勾选/订阅按引用匹配旧对象而失效）
        cts?.Dispose();
    }

    /// <summary>运行期勾选/取消勾选脚本：true 拉起执行线程（故障停用后重新勾选可重新拉起；顺序脚本
    /// 主体执行完不算停用，勾选态下订阅回调仍生效，需重新运行主体时先取消勾选再勾选），
    /// false 打断当前线程、移除其订阅并清理虚拟机；引擎未运行时忽略（Start 时按 Enabled 标志统一拉起）。
    /// _runtimes 列表的查找与换代与 StopAsync 的读取同经 _subLock 互斥（两处当前均在 UI 线程执行，
    /// 锁仅为明确契约）；等待线程退出与退订在锁外进行——RemoveSubscriptions 自身取 _subLock，不可嵌套。</summary>
    public void SetScriptEnabled(LuaScript script, bool enabled)
    {
        if (!IsRunning)
        {
            return;
        }
        Runtime? runtime;
        lock (_subLock)
        {
            runtime = _runtimes.FirstOrDefault(r => r.Script == script);
            if (runtime is null)
            {
                return;
            }
        }
        if (enabled && !runtime.Alive)
        {
            if (runtime.Thread is { IsAlive: true })
            {
                // 旧线程放弃终止（无 wait_ms 的死循环脚本）：换一代全新 Runtime（Gate/CTS/Alive 独立），
                // 避免新旧两线程共享运行态导致日志串台与状态混乱；旧线程随进程退出回收
                Runtime fresh = new() { Index = runtime.Index, Script = script };
                lock (_subLock)
                {
                    _runtimes[runtime.Index] = fresh;
                }
                runtime = fresh;
            }
            runtime.Script.Enabled = true;
            StartThread(runtime);
        }
        else if (!enabled && runtime.Alive)
        {
            runtime.Script.Enabled = false;
            runtime.Alive = false;
            RemoveSubscriptions(runtime);
            runtime.Cts?.Cancel();
            runtime.Thread?.Join(200); // 等旧线程退出再返回，避免随后重新勾选时新旧两线程短暂并存
            runtime.Cts?.Dispose(); // 线程已退出/放弃，释放取消源
            runtime.Cts = null;
            runtime.Lua = null; // 取消勾选：清理虚拟机
        }
    }

    /// <summary>为一个脚本拉起独立执行线程（IsBackground：进程退出自动回收）。
    /// 引擎根取消源为 null 时直接返回（SetScriptEnabled 与 StopAsync 并发的窄窗口）。</summary>
    private void StartThread(Runtime runtime)
    {
        CancellationTokenSource? rootCts = _cts;
        if (rootCts is null)
        {
            return;
        }
        runtime.Cts?.Dispose(); // 重新拉起前释放上一代取消源（故障停用路径不释放，兜底在此）
        runtime.Cts = CancellationTokenSource.CreateLinkedTokenSource(rootCts.Token);
        runtime.Token = runtime.Cts.Token;
        runtime.Alive = true;
        CancellationToken ct = runtime.Cts.Token;
        runtime.Thread = new Thread(() => RunScript(runtime, ct))
        {
            IsBackground = true,
            Name = $"LuaScript:{runtime.Script.Name}",
        };
        runtime.Thread.Start();
    }

    /// <summary>脚本线程主体：构建沙箱实例 → 编译（语法错误上报停用）→ 顺序执行到结束/异常/被打断。
    /// 主体正常执行完毕仅退出线程，不清理虚拟机与订阅；取消勾选/停止/故障时才清理。
    /// MoonSharp Script 非线程安全：Lua 执行与订阅回调全程持脚本 Gate 互斥（wait_ms 内部临时释放）。</summary>
    private void RunScript(Runtime runtime, CancellationToken ct)
    {
        try
        {
            var lua = new Script(SandboxModules);
            runtime.Lua = lua; // 虚拟机随 Runtime 保留：脚本主体执行完后订阅回调仍可在其上执行
            // package 全局表为 HardSandbox 预设内建（枚举无独立标志可裁剪）：require/load 已随 LoadMethods 排除，
            // package 表本身无 IO 能力，但为满足"仅访问 PLC 数据"的边界声明，从全局表移除
            lua.Globals["package"] = DynValue.Nil;
            // print() 输出逐条进脚本控制台（MoonSharp 每次 print 调用回调一次、不带换行，控制台按行展示）；
            // 脚本被停用后残留线程可能仍在 print：Alive=false 时丢弃，避免日志刷屏
            lua.Options.DebugPrint = text =>
            {
                if (runtime.Alive)
                {
                    LogEmitted?.Invoke(runtime.Index, runtime.Script.Name, text);
                }
            };
            RegisterGlobals(lua, runtime, ct);
            DynValue chunk = lua.LoadString(runtime.Script.Code);
            lock (runtime.Gate)
            {
                chunk.Function.Call();
            }
            if (!ct.IsCancellationRequested)
            {
                // 脚本主体执行完毕：不清理虚拟机与订阅（线程退出但 Alive 保持），
                // 订阅回调继续由写入者线程驱动；仅停止引擎/取消勾选时才清理
                LogEmitted?.Invoke(runtime.Index, runtime.Script.Name, "脚本已执行完毕（订阅仍生效）");
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // 引擎停止或脚本被停用打断 wait_ms：正常退出
        }
        catch (Exception ex)
        {
            runtime.Alive = false;
            runtime.Script.Enabled = false;
            RemoveSubscriptions(runtime);
            runtime.Lua = null; // 故障停用：清理虚拟机
            ScriptFaulted?.Invoke(runtime.Index, runtime.Script.Name, ex.GetBaseException());
        }
    }

    /// <summary>注册沙箱全局：read_port/write_port（type：ci=0/di=1/ir=3/hr=4）、订阅函数与 wait_ms——
    /// wait_ms 与 write_port 均临时释放脚本 Gate（wait_ms 阻塞等待、write_port 写数据），期间订阅回调
    /// 等其他逻辑可安全执行该脚本的 Lua；寄存器写入值经 Clamp16 截取到 0~65535。</summary>
    private void RegisterGlobals(Script script, Runtime runtime, CancellationToken ct)
    {
        script.Globals["read_port"] = (Func<DynValue, DynValue, DynValue>)((t, a) =>
        {
            DataArea area = MapArea(ToIntIndex(t, "区号"));
            int addr = ToIntIndex(a, "地址");
            CheckAddress(area, addr, "读取");
            return area switch
            {
                DataArea.Coil => DynValue.NewBoolean(_store.ReadCoils(addr, 1)[0]),
                DataArea.DiscreteInput => DynValue.NewBoolean(_store.ReadDiscreteInputs(addr, 1)[0]),
                DataArea.InputRegister => DynValue.NewNumber(_store.ReadInputRegisters(addr, 1)[0]),
                _ => DynValue.NewNumber(_store.ReadHoldingRegisters(addr, 1)[0]),
            };
        });
        script.Globals["write_port"] = (Action<DynValue, DynValue, DynValue>)((t, a, v) =>
        {
            DataArea area = MapArea(ToIntIndex(t, "区号"));
            int addr = ToIntIndex(a, "地址");
            CheckAddress(area, addr, "写入");
            // 显式契约校验：write_port 仅可在持有脚本 Gate 的上下文（脚本执行/订阅回调）内调用，
            // 否则下方 Monitor.Exit 将抛 SynchronizationLockException
            if (!Monitor.IsEntered(runtime.Gate))
            {
                throw new ScriptRuntimeException("write_port 内部契约违反：调用线程未持脚本 Gate（仅应在脚本执行/回调上下文内调用）");
            }
            // 临时释放脚本 Gate 再写数据：写变化会同步触发订阅回调（回调持 Gate），写者若持 Gate 会死锁；
            // 同线程写自己订阅的端口时回调经重入 Gate 执行
            Monitor.Exit(runtime.Gate);
            try
            {
                switch (area)
                {
                    case DataArea.Coil:
                        _store.WriteCoil(addr, ToBitValue(v, area));
                        break;
                    case DataArea.DiscreteInput:
                        _store.WriteDiscreteInput(addr, ToBitValue(v, area));
                        break;
                    case DataArea.InputRegister:
                        _store.WriteInputRegister(addr, Clamp16(ToNumberValue(v, area)));
                        break;
                    default:
                        _store.WriteRegister(addr, Clamp16(ToNumberValue(v, area)));
                        break;
                }
            }
            finally
            {
                Monitor.Enter(runtime.Gate);
            }
        });
        script.Globals["wait_ms"] = (Action<int>)(ms =>
        {
            if (!Monitor.IsEntered(runtime.Gate))
            {
                throw new ScriptRuntimeException("wait_ms 内部契约违反：调用线程未持脚本 Gate（仅应在脚本执行/回调上下文内调用）");
            }
            Monitor.Exit(runtime.Gate);
            try
            {
                Task.Delay(Math.Max(0, ms), ct).Wait(); // 阻塞当前脚本线程（等价 Thread.Sleep），停止时立即打断
            }
            finally
            {
                Monitor.Enter(runtime.Gate);
            }
        });
        script.Globals["subscribe_port"] = (Action<DynValue, DynValue, Closure>)((t, a, fn) =>
            Subscribe(runtime, ToIntIndex(t, "区号"), ToIntIndex(a, "地址"), fn));
        script.Globals["unsubscribe_port"] = (Action<DynValue, DynValue>)((t, a) =>
            Unsubscribe(runtime, ToIntIndex(t, "区号"), ToIntIndex(a, "地址")));
    }

    /// <summary>位区写入值转换：bool 原样；数值按非零为真（write(0, addr, 1) 置位线圈）。
    /// 其他类型（nil/string/table…）抛带明确提示的 ScriptRuntimeException，不透传底层异常。</summary>
    private static bool ToBitValue(DynValue v, DataArea area)
    {
        if (v.Type != DataType.Boolean && v.Type != DataType.Number)
        {
            throw new ScriptRuntimeException($"区{MapAreaName(area)}写入值必须为数值或布尔值，实际为：{v.Type}");
        }
        return v.Type == DataType.Boolean ? v.Boolean : v.Number != 0;
    }

    /// <summary>寄存器区写入值转换：仅接受数值类型，其他类型抛带明确提示的 ScriptRuntimeException。</summary>
    private static double ToNumberValue(DynValue v, DataArea area)
    {
        if (v.Type != DataType.Number)
        {
            throw new ScriptRuntimeException($"区{MapAreaName(area)}写入值必须为数值，实际为：{v.Type}");
        }
        return v.Number;
    }

    /// <summary>数据区显示名（错误提示用）：线圈/离散输入/输入寄存器/保持寄存器。</summary>
    private static string MapAreaName(DataArea area) => area switch
    {
        DataArea.Coil => "0(ci)",
        DataArea.DiscreteInput => "1(di)",
        DataArea.InputRegister => "3(ir)",
        _ => "4(hr)",
    };

    /// <summary>Lua 数值参数转整（区号/地址）：必须为数值类型且为整数值，否则抛 ScriptRuntimeException
    /// （经 ScriptFaulted 停用脚本并给出明确提示），避免 1.5 之类浮点/字符串参数被 (int) 静默截断或
    /// DynValue.Number 对非数值类型抛出无提示的 InvalidOperationException。</summary>
    private static int ToIntIndex(DynValue v, string label)
    {
        if (v.Type != DataType.Number || v.Number != Math.Floor(v.Number)
            || v.Number < int.MinValue || v.Number > int.MaxValue)
        {
            throw new ScriptRuntimeException($"{label}必须为整数数值，实际为："
                + (v.Type == DataType.Number ? v.Number.ToString() : v.Type.ToString()));
        }
        return (int)v.Number;
    }

    /// <summary>寄存器写入值截取到 0~65535（Lua 数值为 double）：在 double 域 clamp 后再转整，
    /// 避免 (int) 对 NaN/超界浮点的未指定转换结果（写 70000 得 65535 而非 0）。</summary>
    private static ushort Clamp16(double value)
        => (ushort)Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 65535);

    /// <summary>订阅端口值变化：同脚本同端口重复订阅覆盖旧回调；区号/地址非法抛错（经 ScriptFaulted 停用脚本）。
    /// 脚本线程调用，经 _subLock 与写入者线程的事件处理互斥。</summary>
    private void Subscribe(Runtime runtime, int type, int addr, Closure callback)
    {
        DataArea area = MapArea(type);
        CheckAddress(area, addr);
        lock (_subLock)
        {
            _subscriptions.RemoveAll(s => s.Runtime == runtime && s.Area == area && s.Addr == addr);
            _subscriptions.Add(new Subscription
            {
                Runtime = runtime,
                Area = area,
                Addr = addr,
                Callback = callback,
            });
        }
    }

    /// <summary>取消订阅本脚本对指定端口的全部订阅；区号非法抛错。</summary>
    private void Unsubscribe(Runtime runtime, int type, int addr)
    {
        DataArea area = MapArea(type);
        lock (_subLock)
        {
            _subscriptions.RemoveAll(s => s.Runtime == runtime && s.Area == area && s.Addr == addr);
        }
    }

    /// <summary>移除某运行态的全部订阅（线程退出/故障/停用时调用）：按 Runtime 引用匹配，
    /// 不按 Index——重启后新一代 Runtime 与旧代共用脚本下标，按 Index 会跨代误删。</summary>
    private void RemoveSubscriptions(Runtime runtime)
    {
        lock (_subLock)
        {
            _subscriptions.RemoveAll(s => s.Runtime == runtime);
        }
    }

    /// <summary>Modbus 区号 → 数据区（ci=0 线圈 / di=1 离散输入 / ir=3 输入寄存器 / hr=4 保持寄存器），非法区号抛错。</summary>
    private DataArea MapArea(int type) => type switch
    {
        0 => DataArea.Coil,
        1 => DataArea.DiscreteInput,
        3 => DataArea.InputRegister,
        4 => DataArea.HoldingRegister,
        _ => throw new ScriptRuntimeException($"数据类型非法：{type}（仅支持 ci=0 / di=1 / ir=3 / hr=4）"),
    };

    /// <summary>校验地址在对应数据区范围内（订阅永久有效，订阅/读写时即拒绝越界）。</summary>
    private void CheckAddress(DataArea area, int addr, string label = "订阅")
    {
        int size = area switch
        {
            DataArea.Coil => _store.CoilCount,
            DataArea.DiscreteInput => _store.DiscreteInputCount,
            DataArea.InputRegister => _store.InputRegisterCount,
            _ => _store.HoldingRegisterCount,
        };
        if (addr < 0 || addr >= size)
        {
            throw new ScriptRuntimeException($"{label}地址越界：区{area} 地址 {addr}（区大小 {size}）");
        }
    }

    /// <summary>端口变化事件处理（写入者线程同步执行）：按 区+地址 匹配订阅，回调 fn(type, addr, value)
    /// 直接使用事件携带的写入值（并发写入者交错时该值可能是已被覆盖的旧值，最后触发的回调不保证拿到数据区
    /// 当前值——需要强一致请回调内 read_port 回读）。先持 _subLock 取匹配快照（瞬时）再经引擎级 _callbackLock
    /// 串行持各脚本 Gate 回调——_subLock 与 Gate 从不嵌套，避免与脚本线程（持 Gate 调 subscribe_port 时再拿
    /// _subLock）形成锁序死锁；回调内异常停用该脚本。</summary>
    private void OnPortChanged(DataArea area, int addr, ushort value)
    {
        List<Subscription> snapshot = new();
        lock (_subLock)
        {
            foreach (Subscription sub in _subscriptions)
            {
                if (sub.Area == area && sub.Addr == addr
                    && sub.Runtime.Alive && sub.Runtime.Script.Enabled)
                {
                    snapshot.Add(sub);
                }
            }
        }
        if (snapshot.Count == 0)
        {
            return;
        }
        bool isBit = area is DataArea.Coil or DataArea.DiscreteInput;
        foreach (Subscription sub in snapshot)
        {
            Runtime runtime = sub.Runtime;
            if (!runtime.Alive)
            {
                // 已被本批次或并发派发的故障停用（Alive=false）：跳过，避免对同一脚本重复触发 ScriptFaulted
                continue;
            }
            try
            {
                // 引擎级串行回调（_callbackLock → Gate，从不反向）：嵌套写触发的回调链也经同线程可重入进入，
                // 两个脚本线程无法各自持对方 Gate 互相等待（AB-BA 死锁不可能形成）
                lock (_callbackLock)
                lock (runtime.Gate)
                {
                    // 回调签名 fn(type, addr, value)：type 为区号（ci=0/di=1/ir=3/hr=4）
                    DynValue typeNo = DynValue.NewNumber(area switch
                    {
                        DataArea.Coil => 0,
                        DataArea.DiscreteInput => 1,
                        DataArea.InputRegister => 3,
                        _ => 4,
                    });
                    DynValue newValue = isBit ? DynValue.NewBoolean(value != 0) : DynValue.NewNumber(value);
                    sub.Callback.Call(typeNo, DynValue.NewNumber(addr), newValue);
                }
            }
            catch (Exception) when (runtime.Token.IsCancellationRequested)
            {
                // 引擎停止/脚本停用打断回调内 wait_ms：跳过本条（Token 为结构副本，CTS 释放后读取仍安全）
            }
            catch (Exception ex)
            {
                runtime.Alive = false;
                runtime.Script.Enabled = false;
                RemoveSubscriptions(runtime);
                runtime.Lua = null; // 回调故障停用：清理虚拟机
                ScriptFaulted?.Invoke(runtime.Index, runtime.Script.Name, ex.GetBaseException());
            }
        }
    }

    /// <summary>单脚本运行态：独立线程 + 取消源 + 互斥 Gate + 存活标记。
    /// Token 为 CTS Token 的结构副本：停止释放 CTS 后，写入者线程经此读取取消状态不会触碰已释放对象。</summary>
    private sealed class Runtime
    {
        public int Index;
        public LuaScript Script = null!;
        /// <summary>MoonSharp 虚拟机实例：脚本主体执行完毕后仍保留（订阅回调继续可用），
        /// 仅在取消勾选/故障停用/引擎停止时置空清理。</summary>
        public Script? Lua;
        public readonly object Gate = new();
        public CancellationTokenSource? Cts;
        public CancellationToken Token;
        public Thread? Thread;
        public volatile bool Alive;
    }

    /// <summary>单条订阅：脚本运行态 + 端口 + 回调（无基线——写事件仅在值变化时触发，天然免首拍误报）。</summary>
    private sealed class Subscription
    {
        public Runtime Runtime = null!;
        public DataArea Area;
        public int Addr;
        public Closure Callback = null!;
    }
}
