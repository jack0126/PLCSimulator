using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>脚本控制台列表视图（DataContext 为 ScriptViewModel，由 MainWindow 注入）。</summary>
public partial class ScriptLogView : UserControl
{
    public ScriptLogView()
    {
        InitializeComponent();
    }

    /// <summary>滚动到最新一条日志（主窗口轮询发现新日志时调用）。</summary>
    public void ScrollToLatest()
    {
        var list = this.FindControl<ListBox>("ScriptLogList");
        object? last = list?.Items.Count > 0 ? list!.Items[^1] : null;
        if (list is not null && last is not null)
        {
            list.ScrollIntoView(last);
        }
    }
}
