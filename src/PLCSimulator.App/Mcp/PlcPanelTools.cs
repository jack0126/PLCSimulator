using System.ComponentModel;
using System.Text;
using System.Windows;
using ModelContextProtocol.Server;
using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.Mcp;

/// <summary>
/// MCP 工具集：只暴露面板可见点位——输入 / 输入寄存器只读，输出 / 保持寄存器可读写。
/// 读写地址仅接受 MCP 服务启动快照的端口名面板记法（与 MQTT/OPC UA/EtherNet-IP 同一约定：
/// 区改名或点位数调整在下次启动 MCP 服务时生效，快照外旧规范名不再接受），端口说明不参与地址识别，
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

    /// <summary>服务启动快照：四区端口名与点位数（对外寻址与展示范围），与三个协议通道的 CommPointAreas 约定一致。</summary>
    private readonly CommPointAreas _areas;

    /// <summary>注入数据区、面板快照、启动端口名/点位数快照、梯形图引擎（供写入前的驱动锁检查）与调用日志服务。</summary>
    public PlcPanelTools(PlcDataStore store, IPanelSnapshotProvider panel, LadderEngine engine, CommPointAreas areas, McpLogService log)
    {
        _store = store;
        _panel = panel;
        _engine = engine;
        _areas = areas;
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

    /// <summary>面板配置快照（端口说明，按点位序与启动快照数量对齐）；集合在 UI 线程增删，切回 UI 线程读取避免竞态。</summary>
    private SettingsStore.PanelConfig Snapshot()
        => Application.Current is { Dispatcher: var dispatcher } && !dispatcher.CheckAccess()
            ? dispatcher.Invoke(_panel.CaptureConfig)
            : _panel.CaptureConfig();

    /// <summary>地址按启动快照端口名解析（无规范名兜底），端口说明随配置快照读取。</summary>
    private (SettingsStore.PanelConfig Cfg, bool Parsed, TargetRef Target) SnapshotAndParse(string? address)
    {
        bool parsed = TargetRef.TryParse(address, _areas.Candidates(), out TargetRef target);
        return (Snapshot(), parsed, target);
    }

    // ---------- 地址解析 ----------

    /// <summary>校验输入/输出点位：仅接受快照端口名的面板记法（区必须一致），不支持按端口说明匹配。返回 null 表示成功。</summary>
    private string? ResolveBit(bool isInput, string? address, bool parsed, TargetRef target, out int index)
    {
        DataArea area = isInput ? DataArea.DiscreteInput : DataArea.Coil;
        string prefix = _areas.NameFor(area);
        int count = isInput ? _areas.InputCount : _areas.OutputCount;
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

    /// <summary>校验输入/保持寄存器：仅接受快照端口名的面板记法，无端口说明。返回 null 表示成功。</summary>
    private string? ResolveWord(bool isInput, string? address, bool parsed, TargetRef target, out int index)
    {
        DataArea area = isInput ? DataArea.InputRegister : DataArea.HoldingRegister;
        string prefix = _areas.NameFor(area);
        int count = isInput ? _areas.IrCount : _areas.HrCount;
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

    /// <summary>按区取端口说明（越界或空项返回 null）。</summary>
    private static string? Label(SettingsStore.PanelConfig cfg, DataArea area, int index)
    {
        List<string> labels = area switch
        {
            DataArea.DiscreteInput => cfg.XLabels,
            DataArea.Coil => cfg.YLabels,
            DataArea.InputRegister => cfg.IrLabels,
            _ => cfg.HrLabels,
        };
        return index < labels.Count ? labels[index] : null;
    }

    // ---------- 工具 ----------

    /// <summary>工具 list_panel_points：按四个区（端口名取服务启动快照，默认 X / Y / IR / HR）列出面板全部可见点位及当前值。</summary>
    [McpServerTool(Name = "list_panel_points", ReadOnly = true)]
    [Description("列出面板全部可见点位、端口说明与当前值。输入端口/输入寄存器只读，输出端口/保持寄存器可读写；端口说明仅用于识别用途，不能作为地址")]
    public string ListPanelPoints() => Logged("list_panel_points", "", () =>
    {
        SettingsStore.PanelConfig cfg = Snapshot();
        bool[] x = _store.ReadDiscreteInputs(0, _areas.InputCount);
        bool[] y = _store.ReadCoils(0, _areas.OutputCount);
        ushort[] ir = _store.ReadInputRegisters(0, _areas.IrCount);
        ushort[] hr = _store.ReadHoldingRegisters(0, _areas.HrCount);
        var sb = new StringBuilder();
        sb.AppendLine($"{_areas.InputName} 输入端口（只读）:");
        for (int i = 0; i < _areas.InputCount; i++)
        {
            sb.AppendLine($"  {Display(_areas.InputName, i, Label(cfg, DataArea.DiscreteInput, i))} = {(x[i] ? "true" : "false")}");
        }
        sb.AppendLine($"{_areas.OutputName} 输出端口（可读写）:");
        for (int i = 0; i < _areas.OutputCount; i++)
        {
            sb.AppendLine($"  {Display(_areas.OutputName, i, Label(cfg, DataArea.Coil, i))} = {(y[i] ? "true" : "false")}");
        }
        sb.AppendLine($"{_areas.IrName} 输入寄存器（只读）:");
        for (int i = 0; i < _areas.IrCount; i++)
        {
            sb.AppendLine($"  {Display(_areas.IrName, i, Label(cfg, DataArea.InputRegister, i))} = {WordValue(ir[i])}");
        }
        sb.AppendLine($"{_areas.HrName} 保持寄存器（可读写）:");
        for (int i = 0; i < _areas.HrCount; i++)
        {
            sb.AppendLine($"  {Display(_areas.HrName, i, Label(cfg, DataArea.HoldingRegister, i))} = {WordValue(hr[i])}");
        }
        return sb.ToString().TrimEnd();
    });

    /// <summary>工具 read_x：按地址读取输入区点位。</summary>
    [McpServerTool(Name = "read_x", ReadOnly = true)]
    [Description("读取输入端口（只读）")]
    public string ReadX([Description("地址，默认名如 X00（实际端口名以 list_panel_points 返回记法为准）")] string address)
        => Logged("read_x", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(true, address, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadDiscreteInputs(index, 1)[0];
            return $"{Display(_areas.InputName, index, Label(snap.cfg, DataArea.DiscreteInput, index))} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 read_ir：按快照端口名地址读取输入寄存器（不支持端口说明）。</summary>
    [McpServerTool(Name = "read_ir", ReadOnly = true)]
    [Description("读取输入寄存器（只读）")]
    public string ReadIr([Description("地址，默认名如 IR00（实际端口名以 list_panel_points 返回记法为准）")] string address)
        => Logged("read_ir", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(true, address, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            return $"{Display(_areas.IrName, index, Label(snap.cfg, DataArea.InputRegister, index))} = {WordValue(_store.ReadInputRegisters(index, 1)[0])}";
        });

    /// <summary>工具 read_y：按地址读取输出区点位。</summary>
    [McpServerTool(Name = "read_y", ReadOnly = true)]
    [Description("读取输出端口")]
    public string ReadY([Description("地址，默认名如 Y00（实际端口名以 list_panel_points 返回记法为准）")] string address)
        => Logged("read_y", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(false, address, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadCoils(index, 1)[0];
            return $"{Display(_areas.OutputName, index, Label(snap.cfg, DataArea.Coil, index))} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 write_y：按地址写入输出区点位；正被梯形图驱动的点位拒绝写入。</summary>
    [McpServerTool(Name = "write_y")]
    [Description("写入输出端口；被梯形图驱动的点位拒绝写入")]
    public string WriteY(
        [Description("地址，默认名如 Y00（实际端口名以 list_panel_points 返回记法为准）")] string address,
        [Description("true 接通 / false 断开")] bool value)
        => Logged("write_y", $"{address}, {value}", () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveBit(false, address, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            if (_engine.IsLocked(DataArea.Coil, index))
            {
                return $"{_areas.OutputName}{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteCoil(index, value);
            return $"{Display(_areas.OutputName, index, Label(snap.cfg, DataArea.Coil, index))} := {(value ? "true" : "false")} 写入成功";
        });

    /// <summary>工具 read_hr：按快照端口名地址读取保持寄存器（不支持端口说明）。</summary>
    [McpServerTool(Name = "read_hr", ReadOnly = true)]
    [Description("读取保持寄存器")]
    public string ReadHr([Description("地址，默认名如 HR00（实际端口名以 list_panel_points 返回记法为准）")] string address)
        => Logged("read_hr", address, () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(false, address, snap.parsed, snap.target, out int index);
            if (error is not null)
            {
                return error;
            }
            return $"{Display(_areas.HrName, index, Label(snap.cfg, DataArea.HoldingRegister, index))} = {WordValue(_store.ReadHoldingRegisters(index, 1)[0])}";
        });

    /// <summary>工具 write_hr：写入保持寄存器；取值越界或正被梯形图驱动时拒绝写入。</summary>
    [McpServerTool(Name = "write_hr")]
    [Description("写入保持寄存器；被梯形图驱动的点位拒绝写入")]
    public string WriteHr(
        [Description("地址，默认名如 HR00（实际端口名以 list_panel_points 返回记法为准）")] string address,
        [Description("写入值，0~65535 整数")] int value)
        => Logged("write_hr", $"{address}, {value}", () =>
        {
            (SettingsStore.PanelConfig cfg, bool parsed, TargetRef target) snap = SnapshotAndParse(address);
            string? error = ResolveWord(false, address, snap.parsed, snap.target, out int index);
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
                return $"{_areas.HrName}{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteRegister(index, (ushort)value);
            return $"{Display(_areas.HrName, index, Label(snap.cfg, DataArea.HoldingRegister, index))} := {WordValue((ushort)value)} 写入成功";
        });
}
