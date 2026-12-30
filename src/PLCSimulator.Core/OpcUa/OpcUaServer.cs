using Opc.Ua;
using Opc.Ua.Server;
using PLCSimulator.Core.Communication;
using PLCSimulator.Core.Data;

namespace PLCSimulator.Core.OpcUa;

/// <summary>
/// OPC UA 标准服务器子类：仅替换主节点管理器为 <see cref="OpcUaNodeManager"/>，
/// 其余（会话/订阅/服务处理）沿用参考栈默认实现。
/// </summary>
internal sealed class OpcUaServer : StandardServer
{
    private readonly PlcDataStore _store;
    private readonly CommPointAreas _areas;

    public OpcUaServer(PlcDataStore store, CommPointAreas areas)
    {
        _store = store;
        _areas = areas;
    }

    /// <summary>本通道节点管理器（服务器启动后非空）。</summary>
    public OpcUaNodeManager? NodeManager { get; private set; }

    /// <summary>当前活动会话数（上位机连接数）。</summary>
    public int SessionCount => CurrentInstance?.SessionManager.GetSessions().Count ?? 0;

    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        NodeManager = new OpcUaNodeManager(server, configuration, _store, _areas);
        return new MasterNodeManager(server, configuration, null, [NodeManager]);
    }
}
