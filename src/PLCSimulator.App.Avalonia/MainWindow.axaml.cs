using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using PLCSimulator.App.ViewModels;
using PLCSimulator.App.Views;

namespace PLCSimulator.App;

/// <summary>主窗口：UI 刷新走 200ms DispatcherTimer 轮询，不订阅数据区事件。</summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly DispatcherTimer _timer;
    private Window? _panelPopupWindow;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        // 对话框服务：VM 层经 IDialogService 访问系统/窗口对话框，本窗口作为统一 Owner；
        // 关闭应用委托：VM 重启流程需要关闭当前进程，Avalonia 依赖收敛在 View 层注入
        _viewModel = new MainWindowViewModel(new DialogService(this), ShutdownApp);
        DataContext = _viewModel;
        // 日志行 MaxHeight 钳制（对应 WPF RowDefinition DataTrigger）：Avalonia 的 RowDefinition
        // 无 DataContext/样式系统，只能在此订阅 LogCollapsed 设置 MaxHeight；
        // GridSplitter 拖动只写 Height 本地值，MaxHeight 钳制始终生效，展开后保留拖动高度
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ApplyLogRowMaxHeight();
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


    private static void ShutdownApp()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            lifetime.Shutdown();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.LogCollapsed))
        {
            ApplyLogRowMaxHeight();
        }
    }

    /// <summary>日志行收起钳制 42（仅显示工具条）/ 展开上限 220，对应 WPF RowDefinition DataTrigger。</summary>
    private void ApplyLogRowMaxHeight()
    {
        // 行 3 = 日志区行（见 RootGrid.RowDefinitions 注释）
        RootGrid.RowDefinitions[3].MaxHeight = _viewModel.LogCollapsed ? 42 : 220;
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
        PanelViewControl.DataContext = _viewModel.Panel;
        PanelViewControl.SetPopoutButtonVisible(false);

        var placeholder = new TextBlock
        {
            Text = "面板已弹出到独立窗口，关闭该窗口后自动恢复显示。",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
        };
        if (this.TryFindResource("InkMuted", out object? brush) && brush is IBrush ib) placeholder.Foreground = ib;
        PanelTab.Content = placeholder;

        var popup = new Window
        {
            Title = "面板 · 独立窗口",
            Width = 1100,
            Height = 620,
            MinWidth = 1100,
            MaxWidth = 1100,
            MinHeight = 480,
            Padding = new Thickness(5),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = true,
            DataContext = _viewModel,
        };
        if (this.TryFindResource("WindowBg", out object? bg) && bg is IBrush bgb) popup.Background = bgb;
        popup.Closed += (_, _) =>
        {
            _panelPopupWindow = null;
            // Avalonia 关窗后 Window.Content 仍保留视觉父子关系（WPF 关窗即解除），
            // 必须先摘除再迁回面板 Tab，否则 Add 子级时抛"already has a visual parent"
            popup.Content = null;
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

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 有梯形图集合修改未保存时询问：保存并退出 / 放弃修改退出 / 取消关闭。
        // Avalonia 无法在 Closing 中同步弹模态：先取消关闭，模态框出结果后再驱动 Close。
        if (!_closeConfirmed && _viewModel.Ladder.HasUnsavedChanges)
        {
            e.Cancel = true;
            _ = ConfirmAndCloseAsync();
            return;
        }
        // 弹出窗口已解除 Owner 关联，不会随主窗口级联关闭，这里显式关闭；
        // 放在取消检查之后，用户取消退出时弹出窗口不受影响
        _panelPopupWindow?.Close();
        base.OnClosing(e);
    }

    /// <summary>退出确认模态框：await 续体回到 UI 线程后按结果驱动关闭。</summary>
    private async Task ConfirmAndCloseAsync()
    {
        bool? r = await MessageDialog.ShowYesNoCancelAsync(this,
            "有梯形图集合的修改尚未保存，是否保存后退出？\n\n"
            + "是：保存全部修改并退出\n"
            + "否：放弃修改直接退出\n"
            + "取消：返回程序",
            "未保存的修改", ConfirmKind.Warning);
        if (r == null) return; // 取消：返回程序
        if (r == true && !_viewModel.Ladder.SaveAllDirty()) return; // 保存失败：保持标记等待重试
        _closeConfirmed = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _viewModel.ShutdownServices();
        _viewModel.SaveSettings();
        base.OnClosed(e);
    }
}
