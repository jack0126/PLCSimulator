using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>顶部工具栏视图模型：启停按钮（编排逻辑在主 VM，经委托回调）、快照存取、主题下拉与设置入口。</summary>
public partial class ToolbarViewModel : ObservableObject
{
    private readonly PlcDataStore _store;
    private readonly LadderEngine _engine;
    private readonly IStatusReporter _reporter;
    private readonly Action _persistSettings;
    private readonly IDialogService _dialogs;
    private readonly Action _openSettings;

    /// <summary>注入数据源、引擎、状态上报、对话框与主 VM 的启停编排委托，组装启停命令。</summary>
    public ToolbarViewModel(PlcDataStore store, LadderEngine engine, IStatusReporter reporter,
        Func<Task> start, Func<Task> stop, Func<bool> canStart, Func<bool> canStop, Action persistSettings,
        IDialogService dialogs, Action openSettings)
    {
        _store = store;
        _engine = engine;
        _reporter = reporter;
        _persistSettings = persistSettings;
        _dialogs = dialogs;
        _openSettings = openSettings;
        StartCommand = new AsyncRelayCommand(start, canStart);
        StopCommand = new AsyncRelayCommand(stop, canStop);
    }

    // 启停命令持有主 VM 注入的委托；主 VM 的 IsRunning 变化后调用 RefreshConnectionCommands 刷新可用性
    /// <summary>启动命令（执行主 VM StartAsync；可用性=CanStart）。</summary>
    public IRelayCommand StartCommand { get; }
    /// <summary>停止命令（执行主 VM StopAsync；可用性=CanStop）。</summary>
    public IRelayCommand StopCommand { get; }

    /// <summary>主 VM 在连接状态变化时调用，同步启停按钮的可用状态。</summary>
    public void RefreshConnectionCommands()
    {
        ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)StopCommand).NotifyCanExecuteChanged();
    }

    /// <summary>当前主题名（主题下拉绑定；变更立即应用并随 settings.json 落盘）。</summary>
    [ObservableProperty]
    private string _selectedTheme = ThemeManager.Current;

    partial void OnSelectedThemeChanged(string value)
    {
        if (value is null || value == ThemeManager.Current)
        {
            return;
        }
        ThemeManager.Apply(value);
        _persistSettings(); // 主题随 settings.json 持久化
    }

    [RelayCommand]
    private void OpenSettings() => _openSettings();

    // ---------- 快照 ----------

    [RelayCommand]
    private void SaveSnapshot()
    {
        string? path = _dialogs.PickSavePath("PLC 快照|*.json|全部文件|*.*", "snapshot.json", "");
        if (path is null)
        {
            return;
        }
        try
        {
            File.WriteAllText(path, SnapshotService.Capture(_store));
            _reporter.Report($"快照已保存：{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _reporter.Report($"快照保存失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void LoadSnapshot()
    {
        string? path = _dialogs.PickOpenPath("PLC 快照|*.json|全部文件|*.*", "");
        if (path is null)
        {
            return;
        }

        // 载入为全量还原（先清零四区再写入），破坏性操作与主 VM 的 ResetAll 命令同样先确认
        bool engineRunning = _engine.IsRunning;
        string message = engineRunning
            ? "确定载入快照并全量还原吗？\n\n当前四区数据将全部清零后按快照内容写入。\n注意：梯形图引擎运行中，被梯级驱动的地址将在下一扫描周期被重新写入。"
            : "确定载入快照并全量还原吗？\n\n当前四区数据将全部清零后按快照内容写入。";
        if (!_dialogs.Confirm(message, "载入快照", ConfirmKind.Warning))
        {
            return;
        }
        try
        {
            string json = File.ReadAllText(path);
            List<string> errors = SnapshotService.Apply(_store, json);
            _reporter.Report(errors.Count > 0
                ? $"快照载入完成，{errors.Count} 条问题（第一条：{errors[0]}）"
                : $"快照已载入（四区已全量还原）：{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _reporter.Report($"快照载入失败：{ex.Message}");
        }
    }
}
