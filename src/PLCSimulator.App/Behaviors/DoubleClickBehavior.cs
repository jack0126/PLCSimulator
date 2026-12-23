using System.Windows;
using System.Windows.Input;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// 左键双击触发命令的附加行为（纯 MVVM）：为需要“双击才执行”的元素绑定 ViewModel 命令，
/// 免去代码隐藏事件处理器（如梯形图元件格的双击编辑）。
/// 挂在 PreviewMouseDown 隧道事件上识别 ClickCount==2（Button 自身会吞掉 MouseDown，
/// MouseDoubleClick 不一定触发），并过滤非左键按下，避免中键误触；键盘激活请在 XAML 用 KeyBinding 绑同一命令。
/// </summary>
public static class DoubleClickBehavior
{
    /// <summary>双击（左键）时要执行的命令，参数为 null。</summary>
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(DoubleClickBehavior),
            new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject obj) => (ICommand?)obj.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject obj, ICommand? value) => obj.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }
        if (e.OldValue is not null)
        {
            element.PreviewMouseDown -= OnPreviewMouseDown;
        }
        if (e.NewValue is not null)
        {
            element.PreviewMouseDown += OnPreviewMouseDown;
        }
    }

    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 2)
        {
            return;
        }
        if (GetCommand((DependencyObject)sender) is { } command && command.CanExecute(null))
        {
            command.Execute(null);
            e.Handled = true;
        }
    }
}
