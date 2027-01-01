using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PLCSimulator.App.ViewModels;
using PLCSimulator.App.Views;

namespace PLCSimulator.App;

/// <summary>主窗口：UI 刷新走 200ms DispatcherTimer 轮询，不订阅数据区事件。</summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly DispatcherTimer _timer;
    private Window? _panelPopupWindow;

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

    /// <summary>
    /// 面板弹出/回收：把 PanelViewControl 实例整体迁移到独立窗口（同一实例，状态与绑定不丢），
    /// 独立窗口关闭后再迁回面板 Tab。弹出期间面板 Tab 显示占位提示。
    /// </summary>
    private void OnPanelPopoutRequested(object? sender, EventArgs e)
    {
        // 已弹出（如主窗口内按钮被复用触发）：仅激活既有窗口
        if (_panelPopupWindow != null)
        {
            if (_panelPopupWindow.WindowState == WindowState.Minimized)
                _panelPopupWindow.WindowState = WindowState.Normal;
            _panelPopupWindow.Activate();
            return;
        }

        // 显式固化 DataContext：脱离主窗口视觉树后 {Binding Panel} 的继承上下文会失效；
        // 独立窗口自身 DataContext 设为主 VM，保证视图内 AncestorType=Window 的绑定（复位按钮）仍可用
        PanelViewControl.SetCurrentValue(DataContextProperty, _viewModel.Panel);
        PanelViewControl.SetPopoutButtonVisible(false);

        var placeholder = new TextBlock
        {
            Text = "面板已弹出到独立窗口，关闭该窗口后自动恢复显示。",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        PanelTab.Content = placeholder;

        var popup = new Window
        {
            Title = "面板 · 独立窗口",
            FontSize = 14,
            Owner = null,
            Width = 1100,
            Height = 620,
            MinWidth = 1100,
            MaxWidth = 1100,
            MinHeight = 480,
            Padding = new Thickness(5),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = true,
            DataContext = _viewModel,
        };
        popup.SetResourceReference(BackgroundProperty, "WindowBg");
        popup.Closed += (_, _) =>
        {
            _panelPopupWindow = null;
            PanelTab.Content = PanelViewControl;
            PanelViewControl.SetPopoutButtonVisible(true);
        };
        popup.Content = PanelViewControl;
        _panelPopupWindow = popup;
        popup.Show();
    }

    private void OnTick()
    {
        _viewModel.Tick();
        // 底部日志区卡片切换：只滚动当前可见的列表，另一侧新日志标志保留到切换后再消费；
        // 日志区收起时同样不消费标志，保留到重新展开后再定位最新一条
        if (_viewModel.LogCollapsed) return;
        switch (_viewModel.ActiveLogCard)
        {
            case "mcp":
                if (_viewModel.McpLog.ConsumeNewLogsFlag())
                {
                    McpLogPanel.ScrollToLatest();
                }
                break;
            case "script":
                if (_viewModel.Script.ConsumeNewLogsFlag())
                {
                    ScriptLogPanel.ScrollToLatest();
                }
                break;
            default:
                if (_viewModel.CommLog.ConsumeNewLogsFlag())
                {
                    CommLogPanel.ScrollToLatest();
                }
                break;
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
        // 弹出窗口已解除 Owner 关联，不会随主窗口级联关闭，这里显式关闭；
        // 放在取消检查之后，用户取消退出时弹出窗口不受影响
        _panelPopupWindow?.Close();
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
