using System.Windows;
using System.Windows.Threading;
using PLCSimulator.App.ViewModels;
using PLCSimulator.App.Views;

namespace PLCSimulator.App;

/// <summary>主窗口：UI 刷新走 200ms DispatcherTimer 轮询，不订阅数据区事件。</summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly DispatcherTimer _timer;

    public MainWindow()
    {
        InitializeComponent();
        // 对话框服务：VM 层经 IDialogService 访问系统/窗口对话框，本窗口作为统一 Owner
        _viewModel = new MainWindowViewModel(new DialogService(this));
        DataContext = _viewModel;
        Title = $"PLCSimulator · v1.0.0 · {Environment.UserName}";

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    private void OnTick()
    {
        _viewModel.Tick();
        // 底部日志区卡片切换：只滚动当前可见的列表，另一侧新日志标志保留到切换后再消费；
        // 日志区收起时同样不消费标志，保留到重新展开后再定位最新一条
        if (_viewModel.LogCollapsed) return;
        if (_viewModel.ShowMcpLog)
        {
            if (_viewModel.McpLog.ConsumeNewLogsFlag())
            {
                McpLogPanel.ScrollToLatest();
            }
        }
        else if (_viewModel.CommLog.ConsumeNewLogsFlag())
        {
            CommLogPanel.ScrollToLatest();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _viewModel.ShutdownServices();
        _viewModel.SaveSettings();
        base.OnClosed(e);
    }
}
