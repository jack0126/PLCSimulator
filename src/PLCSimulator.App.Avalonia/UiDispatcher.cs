using Avalonia.Threading;

namespace PLCSimulator.App;

/// <summary>UI 线程派发抽象（Avalonia 实现）：语义与 WPF 版一致（非 UI 线程排队派发，UI 线程就地执行）。</summary>
public sealed class UiDispatcher
{
    private UiDispatcher() { }

    /// <summary>Avalonia 的 UIThread 为全局静态，无需捕获，直接返回单例。</summary>
    public static UiDispatcher Capture() => new();

    /// <summary>异步派发到 UI 线程（fire-and-forget）。</summary>
    public void Post(Action action)
    {
        if (!Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.Post(action);
        else action();
    }

    /// <summary>同步派发到 UI 线程并取回结果。</summary>
    public T Invoke<T>(Func<T> func)
    {
        if (!Dispatcher.UIThread.CheckAccess()) return Dispatcher.UIThread.Invoke(func);
        return func();
    }
}
