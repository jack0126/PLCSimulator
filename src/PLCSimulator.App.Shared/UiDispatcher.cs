namespace PLCSimulator.App;

/// <summary>UI 线程派发抽象（共享层）：各应用启动时经 Register 注入平台实现（WPF Dispatcher / Avalonia UIThread），
/// 共享代码仍在 UI 线程构造服务对象时调用 Capture() 获取，语义与原直接用法一致（非 UI 线程排队派发，UI 线程就地执行）。</summary>
public abstract class UiDispatcher
{
    private static Func<UiDispatcher>? _factory;

    /// <summary>平台实现在应用启动最早阶段注册工厂（每次 Capture 新建实例，与 WPF 版捕获当前 Dispatcher 的语义一致）。</summary>
    public static void Register(Func<UiDispatcher> factory) => _factory = factory;

    /// <summary>捕获派发服务对象；未注册平台实现时回退为就地执行并输出跟踪警告（注册缺失属启动接线错误，便于快速定位而非静默吞掉）。</summary>
    public static UiDispatcher Capture()
    {
        if (_factory is { } factory) return factory();
        System.Diagnostics.Trace.TraceWarning("UiDispatcher.Capture 在平台实现注册前被调用（Platform.Register 缺失？），已回退为就地执行。");
        return Inline.Instance;
    }

    /// <summary>异步派发到 UI 线程（fire-and-forget）。</summary>
    public abstract void Post(Action action);

    /// <summary>同步派发到 UI 线程并取回结果。</summary>
    public abstract T Invoke<T>(Func<T> func);

    /// <summary>无平台实现时的回退：调用线程就地执行。</summary>
    private sealed class Inline : UiDispatcher
    {
        public static readonly Inline Instance = new();
        public override void Post(Action action) => action();
        public override T Invoke<T>(Func<T> func) => func();
    }
}
