using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>离散输入表格视图（DataContext 为离散输入区 DiscreteInputsViewModel，由 MainWindow 注入）。</summary>
public partial class DiscreteInputsView : UserControl
{
    public DiscreteInputsView()
    {
        InitializeComponent();
    }
}
