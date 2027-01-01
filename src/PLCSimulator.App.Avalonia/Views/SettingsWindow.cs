using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App.Views;

/// <summary>配置对话框：通讯方式/串口/MQTT/OPC-UA/EtherNet-IP、面板点位与显示设置（数据上下文由主窗口注入）。</summary>
public sealed partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    /// <summary>Avalonia 差异：IsCancel 点击不自动关窗（仅 Esc 生效），需显式关闭。</summary>
    private void Close_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();

}
