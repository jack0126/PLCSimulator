namespace PLCSimulator.App;

/// <summary>UI 线程派发抽象（共享层）：各应用启动时经 Register 注入平台实现（WPF Dispatcher / Avalonia UIThread），
/// 共享代码仍在 UI 线程构造服务对象时调用 Capture() 获取，语义与原直接用法一致（非 UI 线程排队派发，UI 线程就地执行）。</summary>
public abstract class UiDispatcher
{
    private static Func<UiDispatcher>? _factory;

    /// <summary>平台实现在应用启动最早阶段注册工厂（两平台均返回单例：Dispatcher 为平台全局/生命周期单例，无需每次新建）。</summary>
    public static void Register(Func<UiDispatcher> factory) => _factory = factory;

    /// <summary>捕获派发服务对象；未注册平台实现时抛异常（注册缺失属启动接线错误，应尽快暴露而非静默降级）。</summary>
    public static UiDispatcher Capture()
    {
        if (_factory is { } factory) return factory();
        throw new PlatformNotSupportedException("UiDispatcher.Capture 在平台实现注册前被调用（Platform.Register 缺失？）。");
    }

    /// <summary>异步派发到 UI 线程（fire-and-forget）。</summary>
    public abstract void Post(Action action);

    /// <summary>同步派发到 UI 线程并取回结果。</summary>
    public abstract T Invoke<T>(Func<T> func);

    /// <summary>
    /// UI 线程轮询事件（200ms），用于刷新 UI，避免订阅数据区事件导致频繁刷新。
    /// </summary>
    public event EventHandler? Tick;

    protected void OnTick(object? sender, EventArgs e) => Tick?.Invoke(sender, e);
}
