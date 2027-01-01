using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>顶部工具栏视图（DataContext 为 ToolbarViewModel，由 MainWindow 注入）。</summary>
public partial class ToolbarView : UserControl
{
    public ToolbarView()
    {
        InitializeComponent();
    }

}
