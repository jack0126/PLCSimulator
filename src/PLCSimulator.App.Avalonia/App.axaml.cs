using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace PLCSimulator.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 注册 Avalonia 平台实现（UI 线程派发 / 主题资源切换），须先于任何共享层调用
        Platform.Register();
        // 与 WPF 版一致：先应用待导入设置，再在主窗口创建前应用主题
        SettingsStore.ApplyPendingImport();
        ThemeManager.ApplySaved();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
