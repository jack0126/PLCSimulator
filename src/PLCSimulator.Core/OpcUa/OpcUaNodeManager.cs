using Opc.Ua;
using Opc.Ua.Server;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.OpcUa;

/// <summary>
/// PLC 四区 → OPC UA 地址空间节点管理器（<see cref="OpcUaAddressSpace"/> 固定约定的实现载体）：
/// CreateAddressSpace 按面板点位数量与端口名快照建四个文件夹与点位节点（未自定义即 X/Y/IR/HR）；
/// Write 拦截本命名空间节点，校验后直接落 <see cref="PlcDataStore"/>（与 Modbus/MQTT 同权，不检查梯形图地址锁）；
/// 外部变更（Modbus/面板/梯形图写入）由通道定时调 <see cref="SyncFromStore"/> 刷新节点值并推送订阅。
/// </summary>
internal sealed class OpcUaNodeManager : CustomNodeManager2
{
    private readonly PlcDataStore _store;
    private readonly CommPointAreas _areas;
    private readonly Dictionary<NodeId, PlcPoint> _points = new();
    private readonly List<PlcPoint> _pointList = [];
    private int _writeErrorCount;
    private int _writeCount;

    public OpcUaNodeManager(IServerInternal server, ApplicationConfiguration configuration, PlcDataStore store, CommPointAreas areas)
        : base(server, configuration, OpcUaAddressSpace.NamespaceUri)
    {
        _store = store;
        _areas = areas;
    }

    /// <summary>累计成功写入次数（客户端经 write 服务落库）。</summary>
    public int WriteCount => Volatile.Read(ref _writeCount);

    /// <summary>累计写入被拒次数（类型不符/只读区/非法属性），状态栏展示。</summary>
    public int WriteErrorCount => Volatile.Read(ref _writeErrorCount);

    /// <summary>建根文件夹 PLCSimulator 与四区点位节点，挂到 Objects 下。</summary>
    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        lock (Lock)
        {
            base.CreateAddressSpace(externalReferences);
            if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out IList<IReference>? references))
            {
                externalReferences[ObjectIds.ObjectsFolder] = references = [];
            }

            FolderState root = MakeFolder(null, OpcUaAddressSpace.RootName, "PLC 仿真器四区数据");
            root.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
            references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, root));

            FolderState x = MakeFolder(root, _areas.InputName, "离散输入 1x（只读）");
            FolderState y = MakeFolder(root, _areas.OutputName, "线圈 0x（可写）");
            FolderState ir = MakeFolder(root, _areas.IrName, "输入寄存器 3x（只读）");
            FolderState hr = MakeFolder(root, _areas.HrName, "保持寄存器 4x（可写）");

            for (int i = 0; i < _areas.InputCount; i++)
            {
                MakeBitVariable(x, DataArea.DiscreteInput, i, _store.ReadDiscreteInputs(i, 1)[0]);
            }
            for (int i = 0; i < _areas.OutputCount; i++)
            {
                MakeBitVariable(y, DataArea.Coil, i, _store.ReadCoils(i, 1)[0]);
            }
            for (int i = 0; i < _areas.IrCount; i++)
            {
                MakeWordVariable(ir, DataArea.InputRegister, i, _store.ReadInputRegisters(i, 1)[0]);
            }
            for (int i = 0; i < _areas.HrCount; i++)
            {
                MakeWordVariable(hr, DataArea.HoldingRegister, i, _store.ReadHoldingRegisters(i, 1)[0]);
            }

            AddPredefinedNode(SystemContext, root);
        }
    }

    /// <summary>数据区 → 节点值同步：值有变化才更新并清变更掩码（驱动订阅采样），由通道按周期调用。</summary>
    public void SyncFromStore()
    {
        lock (Lock)
        {
            DateTime now = DateTime.UtcNow;
            foreach (PlcPoint point in _pointList)
            {
                if (point.IsBits)
                {
                    bool current = point.Area == DataArea.DiscreteInput
                        ? _store.ReadDiscreteInputs(point.Index, 1)[0]
                        : _store.ReadCoils(point.Index, 1)[0];
                    var node = (BaseDataVariableState<bool>)point.Node;
                    if (node.Value != current)
                    {
                        node.Value = current;
                        node.Timestamp = now;
                        node.ClearChangeMasks(SystemContext, false);
                    }
                }
                else
                {
                    ushort current = point.Area == DataArea.InputRegister
                        ? _store.ReadInputRegisters(point.Index, 1)[0]
                        : _store.ReadHoldingRegisters(point.Index, 1)[0];
                    var node = (BaseDataVariableState<ushort>)point.Node;
                    if (node.Value != current)
                    {
                        node.Value = current;
                        node.Timestamp = now;
                        node.ClearChangeMasks(SystemContext, false);
                    }
                }
            }
        }
    }

    /// <summary>拦截本命名空间点位节点的 Value 写入：校验 → 落 PlcDataStore → 立即回写节点（读后写一致），其余节点交基类。
    /// 1.5.378 异步服务路径经 AsyncNodeManagerAdapter 调本 3 参重载（5 参批处理重载不再被调用）。</summary>
    public override void Write(OperationContext context, IList<WriteValue> nodesToWrite, IList<ServiceResult> errors)
    {
        ServerSystemContext systemContext = SystemContext.Copy(context);
        for (int i = 0; i < nodesToWrite.Count; i++)
        {
            if (!_points.TryGetValue(nodesToWrite[i].NodeId, out PlcPoint point))
            {
                continue; // 非本通道节点（标准服务器节点等）由基类处理
            }
            nodesToWrite[i].Processed = true;
            // 与 SyncFromStore 互斥：节点修改必须在 lock(Lock) 内，避免与定时同步线程竞争
            lock (Lock)
            {
                errors[i] = WritePlcPoint(systemContext, point, nodesToWrite[i]);
            }
        }
        base.Write(context, nodesToWrite, errors);
    }

    private ServiceResult WritePlcPoint(ServerSystemContext context, PlcPoint point, WriteValue wv)
    {
        if (wv.AttributeId != Attributes.Value)
        {
            return Fail(StatusCodes.BadNotWritable);
        }
        if (!string.IsNullOrEmpty(wv.IndexRange))
        {
            return Fail(StatusCodes.BadIndexRangeInvalid);
        }
        if (!OpcUaAddressSpace.IsWritable(point.Area))
        {
            return Fail(StatusCodes.BadNotWritable);
        }

        object? raw = wv.Value?.Value;
        if (point.IsBits)
        {
            if (raw is not bool b)
            {
                return Fail(StatusCodes.BadTypeMismatch);
            }
            _store.WriteCoil(point.Index, b);
            var node = (BaseDataVariableState<bool>)point.Node;
            node.Value = b;
            node.Timestamp = DateTime.UtcNow;
            node.ClearChangeMasks(context, false);
        }
        else
        {
            if (!TryU16(raw, out ushort v))
            {
                return Fail(StatusCodes.BadTypeMismatch);
            }
            _store.WriteRegister(point.Index, v);
            var node = (BaseDataVariableState<ushort>)point.Node;
            node.Value = v;
            node.Timestamp = DateTime.UtcNow;
            node.ClearChangeMasks(context, false);
        }
        Interlocked.Increment(ref _writeCount);
        return ServiceResult.Good;
    }

    private ServiceResult Fail(StatusCode code)
    {
        Interlocked.Increment(ref _writeErrorCount);
        return new ServiceResult(code);
    }

    /// <summary>写值数值宽化校验：接受常见整数类型且必须在 0~65535。</summary>
    private static bool TryU16(object? raw, out ushort value)
    {
        value = 0;
        long? n = raw switch
        {
            byte b => b,
            ushort u => u,
            short s => s,
            int i => i,
            uint u => u,
            long l => l,
            _ => null,
        };
        if (n is null or < 0 or > ushort.MaxValue)
        {
            return false;
        }
        value = (ushort)n.Value;
        return true;
    }

    private FolderState MakeFolder(NodeState? parent, string name, string description)
    {
        var folder = new FolderState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText(name),
            NodeId = new NodeId(name, NamespaceIndex),
            Description = new LocalizedText(description),
        };
        parent?.AddChild(folder);
        return folder;
    }

    private void MakeBitVariable(FolderState parent, DataArea area, int index, bool initial)
    {
        string text = OpcUaAddressSpace.NodeIdText(_areas, area, index);
        byte access = OpcUaAddressSpace.IsWritable(area)
            ? (byte)(AccessLevels.CurrentRead | AccessLevels.CurrentWrite)
            : (byte)AccessLevels.CurrentRead;
        var node = new BaseDataVariableState<bool>(parent)
        {
            SymbolicName = text,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            TypeDefinitionId = new NodeId(68, 0), // BooleanVariableType（规范常量类未导出该成员，用 OPC UA 标准数值 ID）
            BrowseName = new QualifiedName(text, NamespaceIndex),
            DisplayName = new LocalizedText(text),
            NodeId = new NodeId(text, NamespaceIndex),
            DataType = DataTypeIds.Boolean,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = access,
            UserAccessLevel = access,
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            Value = initial,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };
        parent.AddChild(node);
        Register(area, index, node, isBits: true);
    }

    private void MakeWordVariable(FolderState parent, DataArea area, int index, ushort initial)
    {
        string text = OpcUaAddressSpace.NodeIdText(_areas, area, index);
        byte access = OpcUaAddressSpace.IsWritable(area)
            ? (byte)(AccessLevels.CurrentRead | AccessLevels.CurrentWrite)
            : (byte)AccessLevels.CurrentRead;
        var node = new BaseDataVariableState<ushort>(parent)
        {
            SymbolicName = text,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            TypeDefinitionId = new NodeId(76, 0), // UInt16VariableType
            BrowseName = new QualifiedName(text, NamespaceIndex),
            DisplayName = new LocalizedText(text),
            NodeId = new NodeId(text, NamespaceIndex),
            DataType = DataTypeIds.UInt16,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = access,
            UserAccessLevel = access,
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            Value = initial,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };
        parent.AddChild(node);
        Register(area, index, node, isBits: false);
    }

    private void Register(DataArea area, int index, NodeState node, bool isBits)
    {
        var point = new PlcPoint(area, index, node, isBits);
        _points[node.NodeId] = point;
        _pointList.Add(point);
    }

    private readonly record struct PlcPoint(DataArea Area, int Index, NodeState Node, bool IsBits);
}
