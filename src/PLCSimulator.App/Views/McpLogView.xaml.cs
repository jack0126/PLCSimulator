using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>MCP 日志列表视图（DataContext 为 McpLogViewModel，由 MainWindow 注入）。</summary>
public partial class McpLogView : UserControl
{
    public McpLogView()
    {
        InitializeComponent();
    }

    /// <summary>滚动到最新一条日志（主窗口轮询发现新日志时调用）。</summary>
    public void ScrollToLatest()
    {
        if (McpLogList.Items.Count > 0)
        {
            McpLogList.ScrollIntoView(McpLogList.Items[^1]);
        }
    }
}
