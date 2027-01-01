using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Views;

/// <summary>
/// 消息对话框（替代 WPF MessageBox）：代码构建的模态窗口，样式与主题画刷一致。
/// 结果经 ShowDialog&lt;bool?&gt; 返回（Close(result) 传值），由 DialogService 的嵌套消息泵
/// 以同步语义消费；Esc 等价“否/取消”，Enter 触发默认按钮（是/确定）。
/// </summary>
public sealed class MessageDialog : Window
{
    private Button? _defaultButton;

    private MessageDialog(string message, string title, ConfirmKind kind, int buttonMode)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 320;
        Background = FindBrush("WindowBg");

        // Segoe MDL2：警告/疑问/信息图标
        var icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 26,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 14, 0),
            Foreground = FindBrush(buttonMode == 2 || kind == ConfirmKind.Warning ? "Danger" : "Accent"),
            Text = kind == ConfirmKind.Warning ? "" : buttonMode == 1 ? "" : "",
        };

        var text = new TextBlock
        {
            Text = message,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
            Foreground = FindBrush("Ink"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 18, 0, 0),
        };

        // buttonMode: 0=是/否, 1=确定, 2=是/否/取消（主窗口退出确认）
        if (buttonMode != 1)
        {
            var yes = MakeButton("是", "primary");
            yes.Click += (_, _) => Close(true);
            buttons.Children.Add(yes);
            var no = MakeButton("否", null);
            no.Click += (_, _) => Close(false);
            buttons.Children.Add(no);
            if (buttonMode == 2)
            {
                var cancel = MakeButton("取消", null);
                cancel.Click += (_, _) => Close(null);
                buttons.Children.Add(cancel);
            }
            _defaultButton = yes;
        }
        else
        {
            var ok = MakeButton("确定", "primary");
            ok.Click += (_, _) => Close(true);
            buttons.Children.Add(ok);
            _defaultButton = ok;
        }

        var body = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        body.Children.Add(icon);
        body.Children.Add(text);

        var root = new StackPanel { Margin = new Thickness(22, 20, 22, 18), Spacing = 0 };
        root.Children.Add(body);
        root.Children.Add(buttons);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                // Esc：取消模式返回 null（不关闭语义由调用方处理），否则等价“否”
                Close(buttonMode == 2 ? null : (object?)false);
            }
            else if (e.Key == Key.Enter && _defaultButton is { } def)
            {
                def.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        };
    }

    private Button MakeButton(string label, string? styleClass)
    {
        var button = new Button { Content = label, MinWidth = 84 };
        if (styleClass is not null) button.Classes.Add(styleClass);
        return button;
    }

    private IBrush? FindBrush(string key) => this.TryFindResource(key, out object? v) ? v as IBrush : null;

    /// <summary>是/否确认框结果：true=是。</summary>
    public static Task<bool> ShowYesNoAsync(Window owner, string message, string title, ConfirmKind kind)
        => ShowAsync(owner, message, title, kind, 0).ContinueWith(t => t.Result == true);

    /// <summary>是/否/取消确认框结果：true=是，false=否，null=取消。</summary>
    public static Task<bool?> ShowYesNoCancelAsync(Window owner, string message, string title, ConfirmKind kind)
        => ShowAsync(owner, message, title, kind, 2);

    /// <summary>确定提示框。</summary>
    public static Task ShowOkAsync(Window owner, string message, string title, ConfirmKind kind)
        => ShowAsync(owner, message, title, kind, 1);

    private static Task<bool?> ShowAsync(Window owner, string message, string title, ConfirmKind kind, int buttonMode)
    {
        var dialog = new MessageDialog(message, title, kind, buttonMode);
        return dialog.ShowDialog<bool?>(owner);
    }
}
