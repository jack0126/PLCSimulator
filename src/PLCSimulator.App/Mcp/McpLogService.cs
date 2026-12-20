using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;

namespace PLCSimulator.App.Mcp;

/// <summary>MCP 日志行：Category 为「服务」/「连接」/「调用」。</summary>
public sealed record McpLogLine(string Time, string Category, string Text);

/// <summary>
/// MCP 连接与操作日志收集器：写入方为 HTTP 线程池或 UI 线程，统一派发回 UI 线程更新集合，
/// 容量上限自动裁剪；新增计数经 <see cref="ConsumeNew"/> 由主窗口 200ms 轮询消费，驱动日志列表自动滚动。
/// Dispatcher 在构造期（UI 线程）缓存，不依赖运行期 Application.Current，进程退出阶段仍可安全派发。
/// </summary>
public sealed class McpLogService
{
    private const int MaxLines = 200;

    private int _newCount;
    /// <summary>清空代次：Clear 时递增，Add 执行时版本不符则丢弃（防护在途 BeginInvoke 的旧日志在清空后重现）。</summary>
    private int _clearVersion;

    /// <summary>构造期捕获 UI Dispatcher（本类仅在 UI 线程创建，Application.Current 已就绪）。</summary>
    private readonly Dispatcher? _dispatcher = Application.Current?.Dispatcher;

    /// <summary>日志行集合（仅在 UI 线程增删，供视图直接绑定）。</summary>
    public ObservableCollection<McpLogLine> Lines { get; } = new();

    /// <summary>追加一条日志（线程安全）。</summary>
    public void Log(string category, string text)
    {
        var line = new McpLogLine(DateTime.Now.ToString("HH:mm:ss"), category, text);
        int version = Volatile.Read(ref _clearVersion);
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => Add(line, version));
        }
        else
        {
            Add(line, version);
        }
    }

    /// <summary>消费“有新日志”标志（UI 线程轮询调用）。</summary>
    public bool ConsumeNew() => Interlocked.Exchange(ref _newCount, 0) > 0;

    /// <summary>清空日志（UI 线程调用）：递增代次使在途排队的旧日志失效。</summary>
    public void Clear()
    {
        Interlocked.Increment(ref _clearVersion);
        Lines.Clear();
    }

    private void Add(McpLogLine line, int version)
    {
        // 日志在清空前入队（版本过期）：丢弃，避免清空后旧日志重现并误置滚动标志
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
