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
    /// <summary>双击（左键）时要执行的命令，未设置 CommandParameter 时参数为 null。</summary>
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(DoubleClickBehavior),
            new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject obj) => (ICommand?)obj.GetValue(CommandProperty);
    public static void SetCommand(DependencyObject obj, ICommand? value) => obj.SetValue(CommandProperty, value);

    /// <summary>执行命令时传入的参数（如列表项模板内的当前数据项）。</summary>
    public static readonly DependencyProperty CommandParameterProperty =
        DependencyProperty.RegisterAttached(
            "CommandParameter", typeof(object), typeof(DoubleClickBehavior),
            new PropertyMetadata(null));

    public static object? GetCommandParameter(DependencyObject obj) => obj.GetValue(CommandParameterProperty);
    public static void SetCommandParameter(DependencyObject obj, object? value) => obj.SetValue(CommandParameterProperty, value);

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
        if (sender is not DependencyObject element)
        {
            return;
        }
        object? parameter = GetCommandParameter(element);
        if (GetCommand(element) is { } command && command.CanExecute(parameter))
        {
            command.Execute(parameter);
            e.Handled = true;
        }
    }
}
