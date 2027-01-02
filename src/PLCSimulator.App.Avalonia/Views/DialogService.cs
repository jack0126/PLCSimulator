using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>
/// IDialogService 的 Avalonia 实现：所有对话框以主窗口为 Owner，保证模态归属与置顶行为一致。
/// Avalonia 对话框全异步，而 VM 层按 WPF 语义同步取值——用嵌套消息泵（RunJobs + 短休眠）
/// 在 UI 线程上等待 Task 完成，等价 WPF 模态循环的输入泵，保持共享 VM 零改动。
/// 文件对话框差异：Avalonia StorageProvider 不支持任意初始目录（仅 WellKnownFolder），initialDir 忽略。
/// </summary>
public sealed class DialogService(Window owner) : IDialogService
{
    public bool Confirm(string message, string title, ConfirmKind kind)
        => Pump(MessageDialog.ShowYesNoAsync(owner, message, title, kind));

    public void Alert(string message, string title, ConfirmKind kind)
        => Pump(MessageDialog.ShowOkAsync(owner, message, title, kind));

    public string? Prompt(string title, string message, string initialValue)
        => Pump(new InputDialog(title, message, initialValue).ShowDialog<string?>(owner));

    public string? PickSavePath(string filter, string fileName, string initialDir)
    {
        if (owner.StorageProvider is not { CanSave: true } provider) return null;
        var options = new FilePickerSaveOptions
        {
            SuggestedFileName = fileName,
            FileTypeChoices = ParseFilter(filter),
        };
        IStorageItem? item = Pump(provider.SaveFilePickerAsync(options));
        if (item is null) return null;
        string path = item.Path.LocalPath;
        // 对齐 WPF SaveFileDialog.AddExtension：文件名无扩展名时自动补齐（取第一个筛选的首个 *.ext 模式）
        if (System.IO.Path.HasExtension(path)) return path;
        string? pattern = options.FileTypeChoices?.FirstOrDefault()?.Patterns?
            .FirstOrDefault(p => p.StartsWith("*.", StringComparison.Ordinal));
        return pattern is null ? path : path + pattern.Substring(1);
    }

    public string? PickOpenPath(string filter, string initialDir)
    {
        if (owner.StorageProvider is not { CanOpen: true } provider) return null;
        var options = new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = ParseFilter(filter),
        };
        IReadOnlyList<IStorageItem> items = Pump(provider.OpenFilePickerAsync(options));
        return items.Count > 0 ? items[0].Path.LocalPath : null;
    }

    public LadderCellEditModel? ShowLadderCellEdit(LadderCellEditModel current)
    {
        var dialog = new LadderCellEditWindow(current);
        bool? ok = Pump(dialog.ShowDialog<bool?>(owner));
        return ok == true ? dialog.Result : null;
    }

    public (ushort Value, string Label)? ShowPointEdit(string tag, ushort currentValue, string currentLabel, bool canEditLabel)
    {
        var dialog = new PointEditWindow(tag, currentValue, currentLabel, canEditLabel);
        bool? ok = Pump(dialog.ShowDialog<bool?>(owner));
        return ok == true ? (dialog.Value, dialog.Label) : null;
    }

    public (bool Value, string Label)? ShowPointEdit(string tag, bool currentValue, string currentLabel, bool canEditLabel)
    {
        // 复用点位编辑窗口（X/Y 点位模式：数值区替换为单比特通断切换）
        var dialog = new PointEditWindow(tag, currentValue, currentLabel, canEditLabel);
        bool? ok = Pump(dialog.ShowDialog<bool?>(owner));
        return ok == true ? (dialog.BitValue, dialog.Label) : null;
    }

    public void ShowSettings(MainWindowViewModel viewModel)
    {
        var dialog = new SettingsWindow { DataContext = viewModel };
        Pump(dialog.ShowDialog(owner));
    }

    /// <summary>WPF 风格筛选器串（“名称|*.ext;*.ext2|名称2|*.*”）→ Avalonia 类型筛选列表。</summary>
    private static List<FilePickerFileType> ParseFilter(string filter)
    {
        var list = new List<FilePickerFileType>();
        string[] parts = filter.Split('|');
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            list.Add(new FilePickerFileType(parts[i])
            {
                Patterns = parts[i + 1].Split(';')
                    .Select(p => p.Trim()).Where(p => p.Length > 0).ToList(),
            });
        }
        return list;
    }

    /// <summary>嵌套消息泵：处理派发队列与 Win32 原生消息直至 Task 完成（模态循环期间输入/渲染照常），
    /// 等价 WPF 模态循环的输入泵，避免阻塞 UI 线程导致窗口“未响应”。</summary>
    private static T Pump<T>(Task<T> task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            PumpNativeMessages();
            if (!task.IsCompleted) Thread.Sleep(1);
        }
        return task.GetAwaiter().GetResult();
    }

    private static void Pump(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            PumpNativeMessages();
            if (!task.IsCompleted) Thread.Sleep(1);
        }
        task.GetAwaiter().GetResult();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr Hwnd;
        public uint Msg;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out NativeMsg msg, IntPtr hwnd, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMsg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref NativeMsg msg);

    private const uint PMRemove = 1;

    /// <summary>RunJobs 只跑派发队列，不取 Win32 消息队列；嵌套泵需自行分发，否则模态期间输入卡死。</summary>
    private static void PumpNativeMessages()
    {
        // 每轮限量取出，防止鼠标消息风暴饿死派发队列
        for (int i = 0; i < 64; i++)
        {
            if (!PeekMessage(out NativeMsg msg, IntPtr.Zero, 0, 0, PMRemove))
            {
                return;
            }
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }
}
