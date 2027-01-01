using PLCSimulator.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>四区表格页底分页栏控件，DataContext 为 RegisterAreaViewModel。</summary>
public partial class AreaPageBar : UserControl
{
    public AreaPageBar()
    {
        InitializeComponent();
    }


    /// <summary>任一分页输入框失去焦点时提交输入：应用分页窗口并规范化回显。</summary>
    private void PageBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RegisterAreaViewModel vm)
        {
            vm.CommitPageInput();
        }
    }
}
