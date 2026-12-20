using System.Windows.Controls;

namespace PLCSimulator.App.Views;

/// <summary>梯形图编辑视图（DataContext 为 LadderViewModel，由 MainWindow 注入）。</summary>
public partial class LadderView : UserControl
{
    public LadderView()
    {
        InitializeComponent();
    }
}
