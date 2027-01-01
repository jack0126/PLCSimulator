using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>面板监视视图（XAML 与数据上下文由 MainWindow 提供）。</summary>
public partial class PanelView : UserControl
{
    /// <summary>用户点击“独立窗口”按钮，请求把本视图弹出到独立窗口（由 MainWindow 处理迁移）。</summary>
    public event EventHandler? PopoutRequested;

    public PanelView()
    {
        InitializeComponent();
    }


    private void OnPopoutClick(object? sender, RoutedEventArgs e)
    {
        PopoutRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>弹出到独立窗口期间隐藏弹出按钮，恢复嵌入后重新显示。</summary>
    public void SetPopoutButtonVisible(bool visible)
    {
        PopoutButton.IsVisible = visible;
    }
}
