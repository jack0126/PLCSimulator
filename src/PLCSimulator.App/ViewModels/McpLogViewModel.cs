using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace PLCSimulator.App.ViewModels;

/// <summary>MCP 日志视图模型：底部「MCP日志」卡片的数据源；持有的日志服务实例同时注入 MCP 服务主机收集连接与调用日志。</summary>
public partial class McpLogViewModel : ObservableObject
{
    private readonly Mcp.McpLogService _log = new();

    /// <summary>日志服务实例（由主 VM 注入 McpViewModel，供服务主机与工具记录使用）。</summary>
    public Mcp.McpLogService Service => _log;

    /// <summary>日志行集合（透传日志服务，供「MCP日志」卡片列表绑定）。</summary>
    public ObservableCollection<Mcp.McpLogLine> Logs => _log.Lines;

    /// <summary>UI 定时器（200ms）调用：是否有新 MCP 日志需要滚动到底部。</summary>
    public bool ConsumeNewLogsFlag() => _log.ConsumeNew();

    [RelayCommand]
    private void ClearLogs() => _log.Clear();
}
