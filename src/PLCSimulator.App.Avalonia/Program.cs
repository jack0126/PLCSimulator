using Avalonia;

namespace PLCSimulator.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        // 不引入 Inter 字体：全局改用 Segoe UI，与 WPF 版系统默认字体一致
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
