using System.Windows;
using System.Windows.Threading;

namespace PLCSimulator.App;

/// <summary>UI 线程派发抽象（WPF 实现）：构造期捕获 Dispatcher，语义与原直接用法一致（非 UI 线程排队派发，UI 线程就地执行）。</summary>
public sealed class UiDispatcher
{
    private readonly Dispatcher? _dispatcher;

    private UiDispatcher(Dispatcher? dispatcher) => _dispatcher = dispatcher;

    /// <summary>在 UI 线程创建服务对象时调用，捕获当前应用 Dispatcher。</summary>
    public static UiDispatcher Capture() => new(Application.Current?.Dispatcher);

    /// <summary>异步派发到 UI 线程（fire-and-forget）。</summary>
    public void Post(Action action)
    {
        if (_dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(action);
        else action();
    }

    /// <summary>同步派发到 UI 线程并取回结果。</summary>
    public T Invoke<T>(Func<T> func)
    {
        if (_dispatcher is { } d && !d.CheckAccess()) return d.Invoke(func);
        return func();
    }
}
