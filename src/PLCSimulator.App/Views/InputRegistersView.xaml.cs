using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>输入寄存器表格视图（DataContext 为该区 InputRegistersViewModel，由 MainWindow 注入）。</summary>
public partial class InputRegistersView : UserControl
{
    public InputRegistersView() => InitializeComponent();
}
