using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.OpcUa;

/// <summary>
/// OPC UA 固定约定地址空间（纯函数，可单元测试）：Objects 下根文件夹 PLCSimulator，
/// 四个子文件夹按通道启动快照 <see cref="CommPointAreas"/> 的端口名命名
/// （未自定义即规范名 X（离散输入）/Y（线圈）/IR（输入寄存器）/HR（保持寄存器）），
/// 点位节点 NodeId 为本命名空间内字符串 "X00"/"Y03"/"IR07"/"HR12"（0 基偏移、两位补零，与面板显示记法一致）；
/// X/IR 只读（CurrentRead），Y/HR 可读写；数据类型布尔区 bool、寄存器区 UInt16。
/// 解析函数额外接受规范名 X/Y/IR/HR 兜底与不补零写法；但服务端节点文本为补零形式且按精确
/// NodeId 匹配，旧不补零 NodeId（如 "X0"）寻址会得 BadNodeIdUnknown，旧约定客户端需随之迁移。
/// </summary>
public static class OpcUaAddressSpace
{
    /// <summary>通道自定义命名空间 URI。</summary>
    public const string NamespaceUri = "http://plcsimulator.org/opcua";

    /// <summary>根文件夹浏览名。</summary>
    public const string RootName = "PLCSimulator";

    /// <summary>四区规范文件夹名（未自定义端口名时的默认值）。</summary>
    public const string FolderX = Notation.CanonicalInput;
    public const string FolderY = Notation.CanonicalOutput;
    public const string FolderIr = Notation.CanonicalInputRegister;
    public const string FolderHr = Notation.CanonicalHoldingRegister;

    /// <summary>点位 NodeId 文本（如 "HR12"/"X00"，区名取启动快照端口名，编号两位补零与面板显示一致）。</summary>
    public static string NodeIdText(CommPointAreas areas, DataArea area, int index) => areas.NameFor(area) + index.ToString("D2");

    /// <summary>解析点位 NodeId 文本（"IR7" → InputRegister/7）：启动快照端口名与规范名 X/Y/IR/HR
    /// 均可解析，同名冲突时端口名在前，按前缀长度降序保证长前缀先命中。</summary>
    public static bool TryParseNodeIdText(CommPointAreas areas, string? text, out DataArea area, out int index)
    {
        area = default;
        index = -1;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        var candidates = new List<(string Prefix, DataArea Area)>
        {
            (areas.InputName, DataArea.DiscreteInput),
            (areas.OutputName, DataArea.Coil),
            (areas.IrName, DataArea.InputRegister),
            (areas.HrName, DataArea.HoldingRegister),
            (FolderX, DataArea.DiscreteInput),
            (FolderY, DataArea.Coil),
            (FolderIr, DataArea.InputRegister),
            (FolderHr, DataArea.HoldingRegister),
        };
        foreach ((string prefix, DataArea candidate) in candidates
                     .GroupBy(c => c.Prefix, StringComparer.OrdinalIgnoreCase)
                     .Select(g => g.First())
                     .OrderByDescending(c => c.Prefix.Length))
        {
            if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string rest = text[prefix.Length..];
            if (rest.Length == 0 || !int.TryParse(rest, out int parsed) || parsed < 0)
            {
                continue;
            }
            area = candidate;
            index = parsed;
            return true;
        }
        return false;
    }

    /// <summary>该区是否允许客户端写入（仅输出区 Y/HR，输入区 X/IR 只读，与 Modbus/MQTT 约定一致）。</summary>
    public static bool IsWritable(DataArea area) => area is DataArea.Coil or DataArea.HoldingRegister;

    /// <summary>该区是否为位区（bool），否则为寄存器区（UInt16）。</summary>
    public static bool IsBitArea(DataArea area) => area is DataArea.DiscreteInput or DataArea.Coil;
}
