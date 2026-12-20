using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>线圈表格视图（DataContext 为线圈区 CoilsViewModel，由 MainWindow 注入）。</summary>
public partial class CoilsView : UserControl
{
    public CoilsView()
    {
        InitializeComponent();
    }
}
