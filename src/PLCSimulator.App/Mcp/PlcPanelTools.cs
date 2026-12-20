using System.ComponentModel;
using System.Text;
using System.Windows;
using ModelContextProtocol.Server;
using PLCSimulator.App.ViewModels;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.Mcp;

/// <summary>
/// MCP 工具集：只暴露面板可见点位——X 输入 / IR 输入寄存器只读，Y 输出 / HR 保持寄存器可读写。
/// 地址仅接受面板记法（X00 / Y00 / IR00 / HR00），X/Y 额外支持面板别名识别真实端口。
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

    /// <summary>面板配置快照（点位数量与别名）；集合在 UI 线程增删，切回 UI 线程读取避免竞态。</summary>
    private SettingsStore.PanelConfig Snapshot()
        => Application.Current is { Dispatcher: var dispatcher } && !dispatcher.CheckAccess()
            ? dispatcher.Invoke(_panel.CaptureConfig)
            : _panel.CaptureConfig();

    // ---------- 地址解析 ----------

    /// <summary>解析 X/Y 点位：面板记法优先（区必须一致），否则按别名匹配面板点位。返回 null 表示成功。</summary>
    private static string? ResolveBit(bool isInput, string? address, SettingsStore.PanelConfig cfg, out int index)
    {
        string prefix = isInput ? "X" : "Y";
        DataArea area = isInput ? DataArea.DiscreteInput : DataArea.Coil;
        int count = isInput ? cfg.InputCount : cfg.OutputCount;
        index = -1;
        if (TargetRef.TryParse(address, out TargetRef target))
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
        List<string> labels = isInput ? cfg.XLabels : cfg.YLabels;
        string text = (address ?? "").Trim();
        if (text.Length > 0)
        {
            for (int i = 0; i < count && i < labels.Count; i++)
            {
                if (labels[i].Trim().Equals(text, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    return null;
                }
            }
        }
        return $"无法识别 \"{address}\"：请使用 {prefix}00 形式地址或面板别名（可调用 list_panel_points 查询）";
    }

    /// <summary>解析 IR/HR 寄存器：仅接受面板记法，无别名。返回 null 表示成功。</summary>
    private static string? ResolveWord(bool isInput, string? address, SettingsStore.PanelConfig cfg, out int index)
    {
        string prefix = isInput ? "IR" : "HR";
        DataArea area = isInput ? DataArea.InputRegister : DataArea.HoldingRegister;
        int count = isInput ? cfg.IrCount : cfg.HrCount;
        index = -1;
        if (!TargetRef.TryParse(address, out TargetRef target) || target.Area != area)
        {
            return $"地址 \"{address}\" 无效：寄存器地址应形如 {prefix}00（不支持别名）";
        }
        if (target.Address >= count)
        {
            return $"{prefix}{target.Address:D2} 超出面板可见范围（{prefix}00~{prefix}{count - 1:D2}）";
        }
        index = target.Address;
        return null;
    }

    /// <summary>点位显示名：有别名时形如 "Y03(电机)"。</summary>
    private static string Display(string prefix, int index, string? label)
    {
        string tag = $"{prefix}{index:D2}";
        string alias = (label ?? "").Trim();
        return alias.Length > 0 ? $"{tag}({alias})" : tag;
    }

    private static string WordValue(ushort v) => $"{v} (0x{v:X4})";

    // ---------- 工具 ----------

    /// <summary>工具 list_panel_points：按 X / Y / IR / HR 四区列出面板全部可见点位及当前值。</summary>
    [McpServerTool(Name = "list_panel_points", ReadOnly = true)]
    [Description("列出面板全部可见点位及当前值：X 输入端口（只读，可带别名）、Y 输出端口（可读写，可带别名）、IR 输入寄存器（只读）、HR 保持寄存器（可读写）")]
    public string ListPanelPoints() => Logged("list_panel_points", "", () =>
    {
        SettingsStore.PanelConfig cfg = Snapshot();
        bool[] x = _store.ReadDiscreteInputs(0, cfg.InputCount);
        bool[] y = _store.ReadCoils(0, cfg.OutputCount);
        ushort[] ir = _store.ReadInputRegisters(0, cfg.IrCount);
        ushort[] hr = _store.ReadHoldingRegisters(0, cfg.HrCount);
        var sb = new StringBuilder();
        sb.AppendLine("X 输入端口（只读）:");
        for (int i = 0; i < cfg.InputCount; i++)
        {
            sb.AppendLine($"  {Display("X", i, i < cfg.XLabels.Count ? cfg.XLabels[i] : null)} = {(x[i] ? "true" : "false")}");
        }
        sb.AppendLine("Y 输出端口（可读写）:");
        for (int i = 0; i < cfg.OutputCount; i++)
        {
            sb.AppendLine($"  {Display("Y", i, i < cfg.YLabels.Count ? cfg.YLabels[i] : null)} = {(y[i] ? "true" : "false")}");
        }
        sb.AppendLine("IR 输入寄存器（只读）:");
        for (int i = 0; i < cfg.IrCount; i++)
        {
            sb.AppendLine($"  IR{i:D2} = {WordValue(ir[i])}");
        }
        sb.AppendLine("HR 保持寄存器（可读写）:");
        for (int i = 0; i < cfg.HrCount; i++)
        {
            sb.AppendLine($"  HR{i:D2} = {WordValue(hr[i])}");
        }
        return sb.ToString().TrimEnd();
    });

    /// <summary>工具 read_x：按地址或别名读取 X 区输入点位。</summary>
    [McpServerTool(Name = "read_x", ReadOnly = true)]
    [Description("读取面板可见输入端口（X 区，只读）")]
    public string ReadX([Description("地址（如 X00）或输入端口别名")] string address)
        => Logged("read_x", address, () =>
        {
            SettingsStore.PanelConfig cfg = Snapshot();
            string? error = ResolveBit(true, address, cfg, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadDiscreteInputs(index, 1)[0];
            return $"{Display("X", index, index < cfg.XLabels.Count ? cfg.XLabels[index] : null)} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 read_ir：按面板记法地址读取 IR 区输入寄存器（不支持别名）。</summary>
    [McpServerTool(Name = "read_ir", ReadOnly = true)]
    [Description("读取面板可见输入寄存器（IR 区，只读）")]
    public string ReadIr([Description("地址（如 IR00）")] string address)
        => Logged("read_ir", address, () =>
        {
            string? error = ResolveWord(true, address, Snapshot(), out int index);
            if (error is not null)
            {
                return error;
            }
            return $"IR{index:D2} = {WordValue(_store.ReadInputRegisters(index, 1)[0])}";
        });

    /// <summary>工具 read_y：按地址或别名读取 Y 区输出点位。</summary>
    [McpServerTool(Name = "read_y", ReadOnly = true)]
    [Description("读取面板可见输出端口（Y 区）")]
    public string ReadY([Description("地址（如 Y00）或输出端口别名")] string address)
        => Logged("read_y", address, () =>
        {
            SettingsStore.PanelConfig cfg = Snapshot();
            string? error = ResolveBit(false, address, cfg, out int index);
            if (error is not null)
            {
                return error;
            }
            bool value = _store.ReadCoils(index, 1)[0];
            return $"{Display("Y", index, index < cfg.YLabels.Count ? cfg.YLabels[index] : null)} = {(value ? "true" : "false")}";
        });

    /// <summary>工具 write_y：按地址或别名写入 Y 区输出点位；正被梯形图驱动的点位拒绝写入。</summary>
    [McpServerTool(Name = "write_y")]
    [Description("写入面板可见输出端口（Y 区）")]
    public string WriteY(
        [Description("地址（如 Y00）或输出端口别名")] string address,
        [Description("写入值：true 接通 / false 断开")] bool value)
        => Logged("write_y", $"{address}, {value}", () =>
        {
            SettingsStore.PanelConfig cfg = Snapshot();
            string? error = ResolveBit(false, address, cfg, out int index);
            if (error is not null)
            {
                return error;
            }
            if (_engine.IsLocked(DataArea.Coil, index))
            {
                return $"Y{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteCoil(index, value);
            return $"{Display("Y", index, index < cfg.YLabels.Count ? cfg.YLabels[index] : null)} := {(value ? "true" : "false")} 写入成功";
        });

    /// <summary>工具 read_hr：按面板记法地址读取 HR 区保持寄存器（不支持别名）。</summary>
    [McpServerTool(Name = "read_hr", ReadOnly = true)]
    [Description("读取面板可见保持寄存器（HR 区）")]
    public string ReadHr([Description("地址（如 HR00）")] string address)
        => Logged("read_hr", address, () =>
        {
            string? error = ResolveWord(false, address, Snapshot(), out int index);
            if (error is not null)
            {
                return error;
            }
            return $"HR{index:D2} = {WordValue(_store.ReadHoldingRegisters(index, 1)[0])}";
        });

    /// <summary>工具 write_hr：写入 HR 区保持寄存器；取值越界或正被梯形图驱动时拒绝写入。</summary>
    [McpServerTool(Name = "write_hr")]
    [Description("写入面板可见保持寄存器（HR 区），取值 0~65535")]
    public string WriteHr(
        [Description("地址（如 HR00）")] string address,
        [Description("写入值：0~65535 整数")] int value)
        => Logged("write_hr", $"{address}, {value}", () =>
        {
            string? error = ResolveWord(false, address, Snapshot(), out int index);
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
                return $"HR{index:D2} 正由梯形图驱动，写入被拒绝";
            }
            _store.WriteRegister(index, (ushort)value);
            return $"HR{index:D2} := {WordValue((ushort)value)} 写入成功";
        });
}
