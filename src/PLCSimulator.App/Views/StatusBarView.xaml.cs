using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>底部状态栏视图（DataContext 为 StatusBarViewModel，由 MainWindow 注入；全部展示经绑定完成，无事件处理）。</summary>
public partial class StatusBarView : UserControl
{
    public StatusBarView()
    {
        InitializeComponent();
    }
}
