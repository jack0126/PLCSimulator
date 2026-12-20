using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>MCP 服务状态视图（DataContext 为 MainWindowViewModel，由 MainWindow 继承提供）。</summary>
public partial class McpView : UserControl
{
    public McpView()
    {
        InitializeComponent();
    }
}
