using System.ComponentModel;
using System.Text;
using System.Windows;
using ModelContextProtocol.Server;
using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.Mcp;

/// <summary>
/// MCP 工具集：只暴露面板可见点位——输入 / 输入寄存器只读，输出 / 保持寄存器可读写。
/// 读写地址接受面板记法（规范名 X / Y / IR / HR 恒可用，配置页自定义的端口名为等价别名；
/// 展示、提示与地址解析随配置快照在同一次 UI 线程调度内读取，与点位数量同源），端口说明不参与地址识别，
/// 随点位在 list_panel_points 清单与各读写结果中展示（如 Y00(照明灯开关)），供调用方把业务意图映射到地址。
/// 所有错误以文本返回给调用方，不抛异常。
/// </summary>
[McpServerToolType]
public sealed class PlcPanelTools
{
    private readonly PlcDataStore _store;
    private readonly IPanelSnapshotProvider _panel;
    private readonly LadderEngine _engine;
    private readonly McpLogService _log;

    /// <summary>注入数据区、面板快照、梯形图引擎（供写入前的驱动锁检查）与调用日志服务。</summary>
    public PlcPanelTools(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine, McpLogService log)
    {
        _store = store;
        _panel = panel;
        _engine = engine;
        _log = log;
    }

    /// <summary>统一记录工具调用与结果摘要（错误以文本返回，同样记入结果行）。</summary>
    private string Logged(string tool, string args, Func<string> action)
    {
        _log.Log("调用", $"▶ {tool}({args})");
        string result = action();
        _log.Log("调用", $"◀ {Summarize(tool, result)}");
        return result;
    }

    private static string Summarize(string tool, string result)
    {
        if (tool == "list_panel_points")
        {
            return $"返回 {result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length} 行点位清单";
        }
        string first = result.Split('\n')[0].Trim();
        return first.Length > 80 ? first[..80] + "…" : first;
    }

    /// <summary>面板配置快照（点位数量与端口说明）；集合在 UI 线程增删，切回 UI 线程读取避免竞态。</summary>
    private SettingsStore.PanelConfig Snapshot()
        => Application.Current is { Dispatcher: var dispatcher } && !dispatcher.CheckAccess()
            ? dispatcher.Invoke(_panel.CaptureConfig)
            : _panel.CaptureConfig();

    /// <summary>面板配置快照 + 地址解析结果：解析读取全局 <see cref="Notation"/> 可变前缀，
    /// 与配置快照在同一次 UI 线程调度内完成（同一约定见 <see cref="Snapshot"/>），
    /// 线程池线程不再直接读全局状态，改名与解析不会交叠出混合新旧前缀。</summary>
    private (SettingsStore.PanelConfig Cfg, bool Parsed, TargetRef Target) SnapshotAndParse(string? address)
    {
        if (Application.Current is { Dispatcher: var dispatcher } && !dispatcher.CheckAccess())
        {
            return dispatcher.Invoke(() => Capture(address));
        }
        return Capture(address);

        (SettingsStore.PanelConfig, bool, TargetRef) Capture(string? addr)
        {
            SettingsStore.PanelConfig cfg = _panel.CaptureConfig();
            bool parsed = TargetRef.TryParse(addr, out TargetRef target);
            return (cfg, parsed, target);
        }
    }

    // ---------- 地址解析 ----------

    /// <summary>校验输入/输出点位：仅接受面板记法（区必须一致），不支持按端口说明匹配；
    /// 解析结果须来自 <see cref="SnapshotAndParse"/>（UI 线程）。返回 null 表示成功。</summary>
    private static string? ResolveBit(bool isInput, string? address, SettingsStore.PanelConfig cfg,
        bool parsed, TargetRef target, out int index)
    {
        string prefix = isInput ? cfg.InputPrefix : cfg.OutputPrefix;
        DataArea area = isInput ? DataArea.DiscreteInput : DataArea.Coil;
        int count = isInput ? cfg.InputCount : cfg.OutputCount;
        index = -1;
        if (parsed)
        {
            if (target.Area != area)
            {
                return $"地址 \"{address}\" 不属于 {prefix} 区（应形如 {prefix}00）";
            }
            if (target.Address >= count)
            {
                return $"{prefix}{target.Address:D2} 超出面板可见范围（{prefix}00~{prefix}{count - 1:D2}）";
            }
            index = target.Address;
            return null;
        }
        return $"无法识别 \"{address}\"：请使用 {prefix}00 形式地址（可调用 list_panel_points 查询点位与端口说明）";
    }

    /// <summary>校验输入/保持寄存器：仅接受面板记法，无端口说明；
    /// 解析结果须来自 <see cref="SnapshotAndParse"/>（UI 线程）。返回 null 表示成功。</summary>
    private static string? ResolveWord(bool isInput, string? address, SettingsStore.PanelConfig cfg,
        bool parsed, TargetRef target, out int index)
    {
        string prefix = isInput ? cfg.IrPrefix : cfg.HrPrefix;
        DataArea area = isInput ? DataArea.InputRegister : DataArea.HoldingRegister;
        int count = isInput ? cfg.IrCount : cfg.HrCount;
        index = -1;
        if (!parsed || target.Area != area)
        {
            return $"地址 \"{address}\" 无效：寄存器地址应形如 {prefix}00（不支持端口说明）";
        }
        if (target.Address >= count)
        {
            return $"{prefix}{target.Address:D2} 超出面板可见范围（{prefix}00~{prefix}{count - 1:D2}）";
        }
        index = target.Address;
        return null;
    }

    /// <summary>点位显示名：有端口说明时形如 "Y03(电机)"。</summary>
    private static string Display(string prefix, int index, string? label)
    {
        string tag = $"{prefix}{index:D2}";
        string desc = (label ?? "").Trim();
        return desc.Length > 0 ? $"{tag}({desc})" : tag;
    }

    private static string WordValue(ushort v) => $"{v} (0x{v:X4})";

    // ---------- 工具 ----------

    /// <summary>工具 list_panel_points：按四个区（前缀默认 X / Y / IR / HR，可在配置页自定义）列出面板全部可见点位及当前值。</summary>
    [McpServerTool(Name = "list_panel_points", ReadOnly = true)]
    [Description("列出面板全部可见点位、端口说明与当前值。输入端口/输入寄存器只读，输出端口/保持寄存器可读写；端口说明仅用于识别用途，不能作为地址")]
    public string ListPanelPoints() => Logged("list_panel_points", "", () =>
    {
        SettingsStore.PanelConfig cfg = Snapshot();
        bool[] x = _store.ReadDiscreteInputs(0, cfg.InputCount);
        bool[] y = _store.ReadCoils(0, cfg.OutputCount);
        ushort[] ir = _store.ReadInputRegisters(0, cfg.IrCount);
        ushort[] hr = _store.ReadHoldingRegisters(0, cfg.HrCount);
        var sb = new StringBuilder();
        sb.AppendLine($"{cfg.InputPrefix} 输入端口（只读）:");
        for (int i = 0; i < cfg.InputCount; i++)
        {
            sb.AppendLine($"  {Display(cfg.InputPrefix, i, i < cfg.XLabels.Count ? cfg.XLabels[i] : null)} = {(x[i] ? "true" : "false")}");
        }
        sb.AppendLine($"{cfg.OutputPrefix} 输出端口（可读写）:");
        for (int i = 0; i < cfg.OutputCount; i++)
        {
            sb.AppendLine($"  {Display(cfg.OutputPrefix, i, i < cfg.YLabels.Count ? cfg.YLabels[i] : null)} = {(y[i] ? "true" : "false")}");
        }
        sb.AppendLine($"{cfg.IrPrefix} 输入寄存器（只读）:");
        for (int i = 0; i < cfg.IrCount; i++)
        {
            sb.AppendLine($"  {Display(cfg.IrPrefix, i, i < cfg.IrLabels.Count ? cfg.IrLabels[i] : null)} = {WordValue(ir[i])}");
        }
        sb.AppendLine($"{cfg.HrPrefix} 保持寄存器（可读写）:");
        for (int i = 0; i < cfg.HrCount; i++)
        {
            sb.AppendLine($"  {Display(cfg.HrPrefix, i, i < cfg.HrLabels.Count ? cfg.HrLabels[i] : null)} = {WordValue(hr[i])}");
        }
        return sb.ToString().TrimEnd();
    });

    /// <summary>工具 read_x：按地址读取输入区点位。</summary>
    [McpServerTool(Name = "read_x", ReadOnly = true)]
    [Description("读取输入端口（只读）")]
    public string ReadX([Description("地址，如 X00")] string address)
        => Logged("read_x", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(true, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadDiscreteInputs(index, 1)[0];
            return $"{Display(snap.cfg.InputPrefix, index, index < snap.cfg.XLabels.Count ? snap.cfg.XLabels[index] : null)} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 read_ir：按面板记法地址读取输入寄存器（不支持端口说明）。</summary>
    [McpServerTool(Name = "read_ir", ReadOnly = true)]
    [Description("读取输入寄存器（只读）")]
    public string ReadIr([Description("地址，如 IR00")] string address)
        => Logged("read_ir", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(true, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            return $"{Display(snap.cfg.IrPrefix, index, index < snap.cfg.IrLabels.Count ? snap.cfg.IrLabels[index] : null)} = {WordValue(_store.ReadInputRegisters(index, 1)[0])}";
        });

    /// <summary>工具 read_y：按地址读取输出区点位。</summary>
    [McpServerTool(Name = "read_y", ReadOnly = true)]
    [Description("读取输出端口")]
    public string ReadY([Description("地址，如 Y00")] string address)
        => Logged("read_y", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(false, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadCoils(index, 1)[0];
            return $"{Display(snap.cfg.OutputPrefix, index, index < snap.cfg.YLabels.Count ? snap.cfg.YLabels[index] : null)} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 write_y：按地址写入输出区点位；正被梯形图驱动的点位拒绝写入。</summary>
    [McpServerTool(Name = "write_y")]
    [Description("写入输出端口；被梯形图驱动的点位拒绝写入")]
    public string WriteY(
        [Description("地址，如 Y00")] string address,
        [Description("true 接通 / false 断开")] bool value)
        => Logged("write_y", $"{address}, {value}", () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(false, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            if (_engine.IsLocked(DataArea.Coil, index))
            {
                return $"{snap.cfg.OutputPrefix}{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteCoil(index, value);
            return $"{Display(snap.cfg.OutputPrefix, index, index < snap.cfg.YLabels.Count ? snap.cfg.YLabels[index] : null)} := {(value ? "true" : "false")} 写入成功";
        });

    /// <summary>工具 read_hr：按面板记法地址读取保持寄存器（不支持端口说明）。</summary>
    [McpServerTool(Name = "read_hr", ReadOnly = true)]
    [Description("读取保持寄存器")]
    public string ReadHr([Description("地址，如 HR00")] string address)
        => Logged("read_hr", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(false, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            return $"{Display(snap.cfg.HrPrefix, index, index < snap.cfg.HrLabels.Count ? snap.cfg.HrLabels[index] : null)} = {WordValue(_store.ReadHoldingRegisters(index, 1)[0])}";
        });

    /// <summary>工具 write_hr：写入保持寄存器；取值越界或正被梯形图驱动时拒绝写入。</summary>
    [McpServerTool(Name = "write_hr")]
    [Description("写入保持寄存器；被梯形图驱动的点位拒绝写入")]
    public string WriteHr(
        [Description("地址，如 HR00")] string address,
        [Description("写入值，0~65535 整数")] int value)
        => Logged("write_hr", $"{address}, {value}", () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(false, address, snap.cfg, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            if (value is < 0 or > 65535)
            {
                return $"写入值 {value} 超出范围（0~65535）";
            }
            if (_engine.IsLocked(DataArea.HoldingRegister, index))
            {
                return $"{snap.cfg.HrPrefix}{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteRegister(index, (ushort)value);
            return $"{Display(snap.cfg.HrPrefix, index, index < snap.cfg.HrLabels.Count ? snap.cfg.HrLabels[index] : null)} := {WordValue((ushort)value)} 写入成功";
        });
}
