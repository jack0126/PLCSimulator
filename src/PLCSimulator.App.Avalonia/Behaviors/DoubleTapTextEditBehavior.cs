using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// “双击进入编辑、失焦恢复只读”文本框附加行为（对应 WPF LadderView 的 VarField_* 事件处理器）。
/// 目标框初始应设 IsReadOnly=True、Focusable=False、Cursor=Arrow；双击（左键）后解锁聚焦并全选，
/// 失焦统一恢复只读。EnterCommits=True 时回车先刷新 Text 绑定源再把焦点移到下一控件
/// （由 LostFocus 收尾），对应变量名/说明框；梯级说明框接受回车换行，不开启该开关。
/// （Avalonia 的 RegisterAttached 要求宿主类型非静态，故为 sealed 类。）
/// </summary>
public sealed class DoubleTapTextEditBehavior
{
    private DoubleTapTextEditBehavior() { }

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<DoubleTapTextEditBehavior, TextBox, bool>("Enabled", false);

    public static bool GetEnabled(TextBox obj) => obj.GetValue(EnabledProperty);
    public static void SetEnabled(TextBox obj, bool value) => obj.SetValue(EnabledProperty, value);

    /// <summary>回车提交并移焦（对应 WPF 的 VarField_KeyDown），默认关闭。</summary>
    public static readonly AttachedProperty<bool> EnterCommitsProperty =
        AvaloniaProperty.RegisterAttached<DoubleTapTextEditBehavior, TextBox, bool>("EnterCommits", false);

    public static bool GetEnterCommits(TextBox obj) => obj.GetValue(EnterCommitsProperty);
    public static void SetEnterCommits(TextBox obj, bool value) => obj.SetValue(EnterCommitsProperty, value);

    private static readonly AttachedProperty<bool> HookedProperty =
        AvaloniaProperty.RegisterAttached<DoubleTapTextEditBehavior, TextBox, bool>("Hooked");

    static DoubleTapTextEditBehavior()
    {
        EnabledProperty.Changed.AddClassHandler<TextBox>(OnEnabledChanged);
    }

    private static void OnEnabledChanged(TextBox box, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || box.GetValue(HookedProperty)) return;
        box.SetValue(HookedProperty, true);
        // TextBox 自身会吞掉按下事件，须用隧道 + handledEventsToo 保证双击识别（与 DoubleClickBehavior 同理）
        box.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        box.LostFocus += OnLostFocus;
        box.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed
            || sender is not TextBox box)
        {
            return;
        }
        box.IsReadOnly = false;
        box.Focusable = true;
        box.Cursor = new Cursor(StandardCursorType.Ibeam);
        box.Focus();
        box.CaretIndex = box.Text?.Length ?? 0;
        box.SelectAll();
        e.Handled = true;
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box || !GetEnterCommits(box) || box.IsReadOnly)
        {
            return;
        }
        // 先把 Text 绑定源刷新（变量名绑定是 LostFocus 触发），再把焦点移走，由 LostFocus 统一恢复只读
        Avalonia.Data.BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
        if (Avalonia.Controls.TopLevel.GetTopLevel(box) is { } top)
        {
            top.FocusManager?.TryMoveFocus(NavigationDirection.Next);
        }
        e.Handled = true;
    }

    private static void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        box.IsReadOnly = true;
        box.Focusable = false;
        box.Cursor = new Cursor(StandardCursorType.Arrow);
    }
}
