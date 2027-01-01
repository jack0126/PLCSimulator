using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// 左键双击触发命令的附加行为（纯 MVVM）：为需要“双击才执行”的元素绑定 ViewModel 命令，
/// 免去代码隐藏事件处理器（如梯形图元件格的双击编辑）。
/// Avalonia 无 PreviewMouseDown 隧道事件，改在 PointerPressed 隧道阶段（先于 Button 自身处理）
/// 识别 ClickCount==2 并过滤非左键按下，避免中键误触；键盘激活请在 XAML 用 KeyBinding 绑同一命令。
/// </summary>
public sealed class DoubleClickBehavior
{
    private DoubleClickBehavior() { }

    /// <summary>双击（左键）时要执行的命令，未设置 CommandParameter 时参数为 null。</summary>
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<DoubleClickBehavior, Control, ICommand?>("Command");

    public static ICommand? GetCommand(Control obj) => obj.GetValue(CommandProperty);
    public static void SetCommand(Control obj, ICommand? value) => obj.SetValue(CommandProperty, value);

    /// <summary>执行命令时传入的参数（如列表项模板内的当前数据项）。</summary>
    public static readonly AttachedProperty<object?> CommandParameterProperty =
        AvaloniaProperty.RegisterAttached<DoubleClickBehavior, Control, object?>("CommandParameter");

    public static object? GetCommandParameter(Control obj) => obj.GetValue(CommandParameterProperty);
    public static void SetCommandParameter(Control obj, object? value) => obj.SetValue(CommandParameterProperty, value);

    /// <summary>隧道处理器只挂一次（命令反复赋值不重复订阅）。</summary>
    private static readonly AttachedProperty<bool> HookedProperty =
        AvaloniaProperty.RegisterAttached<DoubleClickBehavior, Control, bool>("Hooked");

    static DoubleClickBehavior()
    {
        CommandProperty.Changed.AddClassHandler<Control>(OnCommandChanged);
    }

    private static void OnCommandChanged(Control element, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is null || element.GetValue(HookedProperty)) return;
        element.SetValue(HookedProperty, true);
        // Button 自身会吞掉 PointerPressed，须用隧道 + handledEventsToo 保证双击识别
        element.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (sender is not Control element)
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
