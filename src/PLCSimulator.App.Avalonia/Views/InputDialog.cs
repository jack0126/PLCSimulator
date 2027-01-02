using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace PLCSimulator.App.Views;

/// <summary>
/// 单行文本输入对话框（对应 WPF 版 InputDialog）：代码构建的模态窗口，样式与 MessageDialog 一致。
/// 结果经 ShowDialog&lt;string?&gt; 返回（确定返回去除首尾空白的非空文本，取消/Esc 返回 null），
/// 由 DialogService 的嵌套消息泵以同步语义消费。
/// </summary>
public sealed class InputDialog : Window
{
    private readonly TextBox _input;

    public InputDialog(string title, string message, string initialValue)
    {
        Title = title;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MinWidth = 360;
        Background = FindBrush("WindowBg");

        var text = new TextBlock
        {
            Text = message,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
            Foreground = FindBrush("InkSoft"),
        };

        _input = new TextBox
        {
            Text = initialValue,
            FontSize = 14,
            Margin = new Thickness(0, 10, 0, 0),
            MinHeight = 0,
            Height = 30,
            MaxLength = 50,
            CaretBrush = FindBrush("Ink"),
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 16, 0, 0),
        };
        var cancel = MakeButton("取消", null);
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(cancel);
        var ok = MakeButton("确定", "primary");
        ok.Click += (_, _) => Confirm();
        buttons.Children.Add(ok);

        var root = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
        root.Children.Add(text);
        root.Children.Add(_input);
        root.Children.Add(buttons);
        Content = root;

        Opened += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
            else if (e.Key == Key.Enter)
            {
                Confirm();
            }
        };
    }

    /// <summary>确定：空名不关闭（等待重新输入或取消），非空文本作为对话框结果返回。</summary>
    private void Confirm()
    {
        string value = (_input.Text ?? "").Trim();
        if (value.Length == 0)
        {
            return;
        }
        Close(value);
    }

    private Button MakeButton(string label, string? styleClass)
    {
        var button = new Button { Content = label, MinWidth = 84 };
        if (styleClass is not null) button.Classes.Add(styleClass);
        return button;
    }

    private IBrush? FindBrush(string key) => this.TryFindResource(key, out object? v) ? v as IBrush : null;
}
