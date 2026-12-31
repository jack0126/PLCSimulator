using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.Communication;

/// <summary>面板四区点位数量与端口名（X 离散输入 / Y 线圈 / IR 输入寄存器 / HR 保持寄存器），
/// MQTT、OPC UA、EtherNet/IP 等映射型通道启动时快照一次，作为发布/地址空间暴露的范围与命名；
/// 端口名从 <see cref="Notation"/> 四个静态属性捕获，未自定义时即规范名 X/Y/IR/HR。</summary>
public readonly record struct CommPointAreas(int InputCount, int OutputCount, int IrCount, int HrCount)
{
    /// <summary>离散输入区端口名（默认规范名 X）。</summary>
    public string InputName { get; init; } = Notation.CanonicalInput;
    /// <summary>线圈区端口名（默认规范名 Y）。</summary>
    public string OutputName { get; init; } = Notation.CanonicalOutput;
    /// <summary>输入寄存器区端口名（默认规范名 IR）。</summary>
    public string IrName { get; init; } = Notation.CanonicalInputRegister;
    /// <summary>保持寄存器区端口名（默认规范名 HR）。</summary>
    public string HrName { get; init; } = Notation.CanonicalHoldingRegister;

    /// <summary>按数据区取快照端口名。</summary>
    public readonly string NameFor(DataArea area) => area switch
    {
        DataArea.DiscreteInput => InputName,
        DataArea.Coil => OutputName,
        DataArea.InputRegister => IrName,
        _ => HrName,
    };

    /// <summary>按数据区取小写端口名（MQTT JSON 键名与 topic 段沿用小写约定）。</summary>
    public readonly string LowerNameFor(DataArea area) => NameFor(area).ToLowerInvariant();

    /// <summary>快照端口名解析候选（仅四个快照名，无规范名兜底；重名去重保留前者、长前缀优先），
    /// 供 TargetRef.TryParse 候选重载对外寻址。</summary>
    public readonly IEnumerable<(string Prefix, DataArea Area)> Candidates() =>
        new (string, DataArea)[]
        {
            (InputName, DataArea.DiscreteInput),
            (OutputName, DataArea.Coil),
            (IrName, DataArea.InputRegister),
            (HrName, DataArea.HoldingRegister),
        }
        .GroupBy(c => c.Item1, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.First())
        .OrderByDescending(c => c.Item1.Length);
}
