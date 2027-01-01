using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>16 位二进制编辑行控件，DataContext 为 BinaryBitsViewModel。</summary>
public partial class BitEditRow : UserControl
{
    public BitEditRow()
    {
        InitializeComponent();
    }

}
