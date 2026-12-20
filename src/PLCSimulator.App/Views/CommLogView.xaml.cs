using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>通讯日志列表视图（DataContext 为 CommLogViewModel，由 MainWindow 注入）。</summary>
public partial class CommLogView : UserControl
{
    public CommLogView()
    {
        InitializeComponent();
    }

    /// <summary>滚动到最新一条日志（主窗口轮询发现新日志时调用）。</summary>
    public void ScrollToLatest()
    {
        if (LogList.Items.Count > 0)
        {
            LogList.ScrollIntoView(LogList.Items[^1]);
        }
    }
}
