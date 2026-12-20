using System.Windows;

namespace PLCSimulator.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 在主窗口创建前应用上次保存的主题
        ThemeManager.ApplySaved();
        base.OnStartup(e);
    }
}
