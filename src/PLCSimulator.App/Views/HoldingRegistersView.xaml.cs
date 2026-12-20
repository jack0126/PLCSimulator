using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>保持寄存器表格视图（DataContext 为该区 HoldingRegistersViewModel，由 MainWindow 注入）。</summary>
public partial class HoldingRegistersView : UserControl
{
    public HoldingRegistersView() => InitializeComponent();
}
