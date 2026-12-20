using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>顶部工具栏视图（DataContext 为 MainWindowViewModel，由 MainWindow 继承提供）。</summary>
public partial class ToolbarView : UserControl
{
    public ToolbarView()
    {
        InitializeComponent();
    }
}
