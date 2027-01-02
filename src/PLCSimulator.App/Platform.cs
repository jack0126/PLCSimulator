using System.Windows;
using System.Windows.Threading;

namespace PLCSimulator.App;

/// <summary>WPF 平台实现注册入口：在应用启动最早阶段（ApplySaved 之前）调用一次。</summary>
internal static class Platform
{
    public static void Register()
    {
        // Dispatcher 为应用生命周期单例：首次 Capture 时捕获一次后复用实例
        UiDispatcher.Register(() => WpfUiDispatcher.Instance);
        WpfUiDispatcher.Instance.StartTimer();
        ThemeManager.PlatformApply = ApplyTheme;
    }

    /// <summary>主题资源字典切换（原 WPF ThemeManager.Apply 的平台部分），返回是否替换成功。</summary>
    private static bool ApplyTheme(string theme)
    {
        if (Application.Current is not { } app) return false;
        var dictionaries = app.Resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/Themes/{theme}Theme.xaml", UriKind.Absolute);
        var themeDict = new ResourceDictionary { Source = uri };

        // 移除旧主题字典后插入到最前，保证 Controls.xaml 中的样式引用主题画笔
        for (int i = dictionaries.Count - 1; i >= 0; i--)
        {
            var src = dictionaries[i].Source?.OriginalString ?? "";
            if (src.Contains("/Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("/Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries.RemoveAt(i);
            }
        }
        dictionaries.Insert(0, themeDict);
        return true;
    }

    /// <summary>UI 线程派发（WPF 实现）：构造期捕获 Dispatcher，非 UI 线程排队派发，UI 线程就地执行。</summary>
    private sealed class WpfUiDispatcher : UiDispatcher
    {
        /// <summary>静态初始化在首次访问（即首次 Capture）时执行，捕获时机与原每次新建的写法一致。</summary>
        public static readonly WpfUiDispatcher Instance = new(Application.Current?.Dispatcher);

        private readonly Dispatcher? _dispatcher;

        private WpfUiDispatcher(Dispatcher? dispatcher) => _dispatcher = dispatcher;

        public override void Post(Action action)
        {
            if (_dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(action);
            else action();
        }

        public override T Invoke<T>(Func<T> func)
        {
            if (_dispatcher is { } d && !d.CheckAccess()) return d.Invoke(func);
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
