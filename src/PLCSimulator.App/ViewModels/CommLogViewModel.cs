using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PLCSimulator.Core.Logging;

namespace PLCSimulator.App.ViewModels;

/// <summary>通讯日志视图模型：从 TrafficLog 增量拉取报文，支持暂停、RX/TX 过滤与清空；UI 列表有上限截断。</summary>
public partial class CommLogViewModel : ObservableObject
{
    private const int MaxUiLogLines = 2000;

    private readonly TrafficLog _trafficLog;
    /// <summary>上次刷新时 TrafficLog 的累计报文总数（单调，Clear 后归零）。</summary>
    private int _lastLogTotal;
    private bool _hasNewLogs;

    /// <summary>绑定与 TCP/RTU 服务共用的报文环形日志源。</summary>
    public CommLogViewModel(TrafficLog trafficLog)
    {
        _trafficLog = trafficLog;
    }

    /// <summary>UI 列表数据源（按过滤条件重建，超上限截断旧条目）。</summary>
    public ObservableCollection<LogLine> Logs { get; } = new();

    /// <summary>是否暂停刷新（暂停期间不追加新报文）。</summary>
    [ObservableProperty]
    private bool _isLogPaused;

    /// <summary>是否显示 RX 报文（切换后重建列表）。</summary>
    [ObservableProperty]
    private bool _showRx = true;

    /// <summary>是否显示 TX 报文（切换后重建列表）。</summary>
    [ObservableProperty]
    private bool _showTx = true;

    partial void OnShowRxChanged(bool value) => Rebuild();

    partial void OnShowTxChanged(bool value) => Rebuild();

    /// <summary>UI 定时器（200ms）调用：追加自上次刷新以来新增的报文。</summary>
    public void Refresh()
    {
        if (IsLogPaused)
        {
            return;
        }

        // 以累计总数（单调递增）计算新增条数，环形覆盖不再影响增量判断
        int total = _trafficLog.RxCount + _trafficLog.TxCount;
        TrafficLogEntry[] snapshot = _trafficLog.Snapshot();
        int newCount = Math.Max(0, total - _lastLogTotal);
        if (newCount >= snapshot.Length)
        {
            // 首次、日志被清空或新增超过缓冲容量：全量重建
            Logs.Clear();
            newCount = snapshot.Length;
        }
        for (int i = snapshot.Length - newCount; i < snapshot.Length; i++)
        {
            TrafficLogEntry entry = snapshot[i];
            bool isRx = entry.Direction == TrafficDirection.Rx;
            if (isRx ? ShowRx : ShowTx)
            {
                Logs.Add(new LogLine(
                    entry.Timestamp.ToString("HH:mm:ss.fff"),
                    isRx ? "RX" : "TX",
                    entry.Text ?? entry.Hex));
                _hasNewLogs = true;
            }
        }
        _lastLogTotal = total;
        while (Logs.Count > MaxUiLogLines)
        {
            Logs.RemoveAt(0);
        }
    }

    /// <summary>清空列表并复位增量基线（主服务启动与清空命令共用）。</summary>
    public void Reset()
    {
        Logs.Clear();
        _lastLogTotal = 0;
        _hasNewLogs = false;
    }

    /// <summary>是否产生了新日志（供 UI 自动滚动，取后复位）。</summary>
    public bool ConsumeNewLogsFlag()
    {
        bool value = _hasNewLogs;
        _hasNewLogs = false;
        return value;
    }

    [RelayCommand]
    private void ClearLog()
    {
        _trafficLog.Clear();
        Reset();
    }

    private void Rebuild()
    {
        Logs.Clear();
        _lastLogTotal = 0;
        Refresh();
    }
}
