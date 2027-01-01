using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>MCP 连接与操作日志列表视图（DataContext 为 McpLogViewModel，由 MainWindow 注入）。</summary>
public partial class McpLogView : UserControl
{
    public McpLogView()
    {
        InitializeComponent();
    }


    /// <summary>滚动到最新一条日志（主窗口轮询发现新日志时调用）。</summary>
    public void ScrollToLatest()
    {
        var list = this.FindControl<ListBox>("McpLogList");
        object? last = list?.Items.Count > 0 ? list!.Items[^1] : null;
        if (list is not null && last is not null)
        {
            list.ScrollIntoView(last);
        }
    }
}
