using System.Collections.ObjectModel;

namespace PLCSimulator.App.ViewModels;

/// <summary>脚本控制台日志行：Script 为来源脚本名。</summary>
public sealed record ScriptLogLine(string Time, string Script, string Text);

/// <summary>
/// 脚本控制台日志收集器：写入方为脚本线程与写入者线程（print/引擎事件/故障路径），统一派发回 UI 线程更新集合，
/// 容量上限自动裁剪；
/// 新增计数经 <see cref="ConsumeNew"/> 由主窗口 200ms 轮询消费，驱动日志列表自动滚动。
/// 派发器在构造期（UI 线程）捕获，进程退出阶段仍可安全派发。
/// </summary>
public sealed class ScriptLogService
{
    private const int MaxLines = 200;

    private int _newCount;
    /// <summary>清空代次：Clear 时递增，Add 执行时版本不符则丢弃（防护在途排队的旧日志在清空后重现）。</summary>
    private int _clearVersion;

    /// <summary>构造期捕获 UI 线程派发器（本类仅在 UI 线程创建）。</summary>
    private readonly UiDispatcher _ui = UiDispatcher.Capture();

    /// <summary>日志行集合（仅在 UI 线程增删，供视图直接绑定）。</summary>
    public ObservableCollection<ScriptLogLine> Lines { get; } = new();

    /// <summary>追加一条日志（线程安全）。</summary>
    public void Log(string script, string text)
    {
        var line = new ScriptLogLine(DateTime.Now.ToString("HH:mm:ss"), script, text);
        int version = Volatile.Read(ref _clearVersion);
        _ui.Post(() => Add(line, version));
    }

    /// <summary>消费"有新日志"标志（UI 线程轮询调用）。</summary>
    public bool ConsumeNew() => Interlocked.Exchange(ref _newCount, 0) > 0;

    /// <summary>清空日志（UI 线程调用）：递增代次使在途排队的旧日志失效，并复位新日志计数
    /// （对齐 CommLogViewModel 清空即重置滚动标志的惯例，避免清空后一次空列表滚动）。</summary>
    public void Clear()
    {
        Interlocked.Increment(ref _clearVersion);
        Interlocked.Exchange(ref _newCount, 0);
        Lines.Clear();
    }

    private void Add(ScriptLogLine line, int version)
    {
        if (version != Volatile.Read(ref _clearVersion))
        {
            return;
        }
        Interlocked.Increment(ref _newCount);
        Lines.Add(line);
        while (Lines.Count > MaxLines)
        {
            Lines.RemoveAt(0);
        }
    }
}
