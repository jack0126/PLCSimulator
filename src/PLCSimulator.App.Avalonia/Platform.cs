using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;

namespace PLCSimulator.App;

/// <summary>Avalonia 平台实现注册入口：在应用启动最早阶段（ApplySaved 之前）调用一次。</summary>
internal static class Platform
{
    /// <summary>当前插入应用资源的主题字典（按标识移除旧字典，替代 WPF 的 Source 匹配）。</summary>
    private static ResourceDictionary? _currentDict;

    public static void Register()
    {
        // Avalonia 的 UIThread 为全局静态，派发器无状态，单例复用即可（无需每次 Capture 新建）
        UiDispatcher.Register(() => AvaUiDispatcher.Instance);
        AvaUiDispatcher.Instance.StartTimer();
        ThemeManager.PlatformApply = ApplyTheme;
    }

    /// <summary>主题资源字典切换（原 Avalonia ThemeManager.Apply 的平台部分），返回是否替换成功。</summary>
    private static bool ApplyTheme(string theme)
    {
        var uri = new Uri($"avares://PLCSimulator.App.Avalonia/Themes/{theme}Theme.axaml", UriKind.Absolute);
        var themeDict = (ResourceDictionary)AvaloniaXamlLoader.Load(uri);

        if (Application.Current is not { } app) return false;

        // 同步 Fluent 的主题变体：未重模板的控件（TextBox/DataGrid 选中态等）按 RequestedThemeVariant
        // 解析内置 ThemeDictionaries 的前景/选中画笔。只换自定义字典时系统深色模式下亮色主题仍取
        // 深色变体（白字白底），编辑值不可见
        app.RequestedThemeVariant = theme == ThemeManager.Dark ? ThemeVariant.Dark : ThemeVariant.Light;

        var dictionaries = app.Resources.MergedDictionaries;
        // 移除旧主题字典后插入到最前，保证 Controls 样式引用主题画笔
        if (_currentDict is not null) dictionaries.Remove(_currentDict);
        dictionaries.Insert(0, themeDict);

        _currentDict = themeDict;
        return true;
    }

    /// <summary>UI 线程派发（Avalonia 实现）：语义与 WPF 版一致（非 UI 线程排队派发，UI 线程就地执行）。</summary>
    private sealed class AvaUiDispatcher : UiDispatcher
    {
        /// <summary>无状态，全局复用一个实例。</summary>
        public static readonly AvaUiDispatcher Instance = new();

        public override void Post(Action action)
        {
            if (!Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.Post(action);
            else action();
        }

        public override T Invoke<T>(Func<T> func)
        {
            if (!Dispatcher.UIThread.CheckAccess()) return Dispatcher.UIThread.Invoke(func);
            return func();
        }

        private DispatcherTimer? _timer;
        public void StartTimer()
        {
            // 重入守卫：Register 重复调用时不重复创建计时器（旧的计时器无法停止，会造成重复 Tick）
            if (_timer is not null) return;
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200),
            };
            _timer.Tick += OnTick;
            _timer.Start();
        }
    }
}
