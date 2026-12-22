using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>顶部工具栏视图（DataContext 为 ToolbarViewModel，由 MainWindow 注入；全部交互经绑定完成，无事件处理）。</summary>
public partial class ToolbarView : UserControl
{
    public ToolbarView()
    {
        InitializeComponent();
    }
}
