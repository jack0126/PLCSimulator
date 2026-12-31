using System.Windows;

namespace PLCSimulator.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 注册 WPF 平台实现（UI 线程派发 / 主题资源切换），须先于任何共享层调用
        Platform.Register();
        // 先应用上次导入的待生效设置（存在 _will_be_import_settings_ 时整体替换配置目录）
        SettingsStore.ApplyPendingImport();
        // 在主窗口创建前应用上次保存的主题
        ThemeManager.ApplySaved();
        base.OnStartup(e);
    }
}
