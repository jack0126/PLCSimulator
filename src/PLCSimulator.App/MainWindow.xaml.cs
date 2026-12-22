using System.Reflection;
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
        // 对话框服务：VM 层经 IDialogService 访问系统/窗口对话框，本窗口作为统一 Owner；
        // 关闭应用委托：VM 重启流程需要关闭当前进程，WPF 依赖收敛在 View 层注入
        _viewModel = new MainWindowViewModel(new DialogService(this), () => Application.Current.Shutdown());
        DataContext = _viewModel;
        // 版本号取自 csproj 的 <Version>（编译时写入 InformationalVersion），发布时只改 csproj；
        // SDK 在 git 仓库构建时会以 "+<commit>" 追加源码版本，按 "+" 分割取主版本段
        var version = (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "0.0.0").Split('+')[0];
        Title = $"PLCSimulator · v{version} · {Environment.UserName}";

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

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 有梯形图集合修改未保存时询问：保存并退出 / 放弃修改退出 / 取消关闭
        if (_viewModel.Ladder.HasUnsavedChanges)
        {
            var result = MessageBox.Show(
                "有梯形图集合的修改尚未保存，是否保存后退出？\n\n"
                + "是：保存全部修改并退出\n"
                + "否：放弃修改直接退出\n"
                + "取消：返回程序",
                "未保存的修改",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);
            if (result == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (result == MessageBoxResult.Yes && !_viewModel.Ladder.SaveAllDirty())
            {
                // 有集合保存失败（失败原因已写入日志区），保持标记并取消关闭等待重试
                e.Cancel = true;
                return;
            }
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _viewModel.ShutdownServices();
        _viewModel.SaveSettings();
        base.OnClosed(e);
    }
}
