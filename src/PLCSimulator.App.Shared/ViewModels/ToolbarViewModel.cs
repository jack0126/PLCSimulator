using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Data;
using PLCSimulator.Core.Ladder;

namespace PLCSimulator.App.ViewModels;

/// <summary>顶部工具栏视图模型：启停按钮（编排逻辑在主 VM，经委托回调）、快照存取、设置导入导出、主题下拉与设置入口。</summary>
public partial class ToolbarViewModel : ObservableObject
{
    private readonly PlcDataStore _store;
    private readonly LadderEngine _engine;
    private readonly IStatusReporter _reporter;
    private readonly Action _persistSettings;
    private readonly Action _persistScript;
    private readonly IDialogService _dialogs;
    private readonly Action _openSettings;
    private readonly Action _restartApp;
    private readonly Func<bool> _canExportImport;
    private readonly Func<bool> _hasUnsavedLadderChanges;

    /// <summary>注入数据源、引擎、状态上报、对话框与主 VM 的启停编排委托，组装启停命令。</summary>
    public ToolbarViewModel(PlcDataStore store, LadderEngine engine, IStatusReporter reporter,
        Func<Task> start, Func<Task> stop, Func<bool> canStart, Func<bool> canStop, Action persistSettings,
        Action persistScript, IDialogService dialogs, Action openSettings, Action restartApp, Func<bool> canExportImport,
        Func<bool> hasUnsavedLadderChanges)
    {
        _store = store;
        _engine = engine;
        _reporter = reporter;
        _persistSettings = persistSettings;
        _persistScript = persistScript;
        _dialogs = dialogs;
        _openSettings = openSettings;
        _restartApp = restartApp;
        _canExportImport = canExportImport;
        _hasUnsavedLadderChanges = hasUnsavedLadderChanges;
        StartCommand = new AsyncRelayCommand(start, canStart);
        StopCommand = new AsyncRelayCommand(stop, canStop);
    }

    // 启停命令持有主 VM 注入的委托；主 VM 的 IsRunning 变化后调用 RefreshConnectionCommands 刷新可用性
    /// <summary>启动命令（执行主 VM StartAsync；可用性=CanStart）。</summary>
    public IRelayCommand StartCommand { get; }
    /// <summary>停止命令（执行主 VM StopAsync；可用性=CanStop）。</summary>
    public IRelayCommand StopCommand { get; }

    /// <summary>主 VM 在连接状态变化时调用，同步启停按钮与设置导入导出按钮的可用状态。</summary>
    public void RefreshConnectionCommands()
    {
        ((AsyncRelayCommand)StartCommand).NotifyCanExecuteChanged();
        ((AsyncRelayCommand)StopCommand).NotifyCanExecuteChanged();
        ExportSettingsCommand.NotifyCanExecuteChanged();
        ImportSettingsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>任一服务（TCP 或 RTU）运行中时禁用设置导入导出（导入需重启，运行中重启会中断服务）。</summary>
    private bool CanExportImport() => _canExportImport();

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

    /// <summary>设置下拉菜单是否展开（箭头 ToggleButton 与 Popup 双向绑定；菜单项命令执行时收起）。</summary>
    [ObservableProperty]
    private bool _isSettingsMenuOpen;

    // ---------- 设置导入导出 ----------

    // 导出：settings.json、Ladders 目录与 scripts.lua 完整打进 zip（顶层同名条目）；导入：解压到配置目录下的暂存目录，下次启动整体替换

    [RelayCommand(CanExecute = nameof(CanExportImport))]
    private void ExportSettings()
    {
        IsSettingsMenuOpen = false;
        // 导出会打包 Ladders 目录：有梯形图集合修改未保存时导出的 zip 缺最新内容，拒绝导出，先处理完再试
        if (_hasUnsavedLadderChanges())
        {
            _dialogs.Alert("有梯形图集合的修改尚未保存，无法导出设置。\n\n请先保存或放弃全部修改后再执行导出。", "无法导出设置", ConfirmKind.Warning);
            _reporter.Report("设置导出已取消：存在未保存的梯形图修改");
            return;
        }
        // 先把当前内存中的设置与脚本落盘，保证导出的 zip 包含最新配置
        _persistSettings();
        _persistScript();
        string defaultName = $"PLCSimulator设置-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        string? path = _dialogs.PickSavePath("压缩包|*.zip|全部文件|*.*", defaultName, "");
        if (path is null)
        {
            return;
        }
        try
        {
            SettingsStore.ExportToZip(path);
            _reporter.Report($"设置已导出（settings.json、Ladders 目录与 scripts.lua）：{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _reporter.Report($"设置导出失败：{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportImport))]
    private void ImportSettings()
    {
        IsSettingsMenuOpen = false;
        // 导入会整体替换 Ladders 目录并强制重启：有梯形图集合修改未保存时拒绝导入，先处理完再试
        if (_hasUnsavedLadderChanges())
        {
            _dialogs.Alert("有梯形图集合的修改尚未保存，无法导入设置。\n\n请先保存或放弃全部修改后再执行导入。", "无法导入设置", ConfirmKind.Warning);
            _reporter.Report("设置导入已取消：存在未保存的梯形图修改");
            return;
        }
        string? path = _dialogs.PickOpenPath("压缩包|*.zip|全部文件|*.*", "");
        if (path is null)
        {
            return;
        }

        // 破坏性操作先确认：导入的 zip 解压到暂存目录，下次启动时整体替换配置目录
        string message = "确定导入设置吗？\n\n压缩包内容将暂存到配置目录，重启应用时整体替换 %AppData%\\PLCSimulator 下的全部内容（含 settings.json、Ladders 目录与 scripts.lua）。\n脚本编辑器中未保存的修改将丢失，请先保存或复制到别处。\n导入后将强制重启应用。";
        if (!_dialogs.Confirm(message, "导入设置", ConfirmKind.Warning))
        {
            return;
        }
        try
        {
            SettingsStore.ImportFromZip(path);
            _reporter.Report($"设置已导入（暂存到 {SettingsStore.PendingImportDirName}，即将重启应用生效）：{path}");

            // 导入完成强制重启；重启前主 VM 标记跳过关窗时的内存设置回写，避免覆盖刚导入的配置
            _restartApp();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _reporter.Report($"设置导入失败：{ex.Message}");
        }
    }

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
