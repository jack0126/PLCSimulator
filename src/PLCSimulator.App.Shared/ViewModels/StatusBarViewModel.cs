using CommunityToolkit.Mvvm.ComponentModel;

namespace PLCSimulator.App.ViewModels;

/// <summary>底部状态栏视图模型：运行状态胶囊、报文统计与操作提示（状态由主 VM 写入，视图经绑定消费）。</summary>
public partial class StatusBarViewModel : ObservableObject
{
    /// <summary>运行状态文本（已停止 / 运行中等）。</summary>
    [ObservableProperty]
    private string _statusText = "已停止";

    /// <summary>统计文本（当前为 RX/TX 报文计数，RTU 有 CRC 错误时附计数）。</summary>
    [ObservableProperty]
    private string _statText = "";

    /// <summary>操作提示（如地址锁定拒绝、启动失败原因），空文本时视图隐藏。</summary>
    [ObservableProperty]
    private string _hintText = "";

    /// <summary>任一通讯通道运行中，驱动状态胶囊圆点与底色。</summary>
    [ObservableProperty]
    private bool _isRunning;
}
