using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// 梯级拖拽调序附加行为（纯 MVVM）：把指针事件翻译成视图模型命令，视图代码后置不再包含事件逻辑。
/// 用法：梯级 ListBox 设 Enabled="True"，绑定 MoveCommand/FinishedCommand 与 IsLocked（引擎运行中禁拖）；
/// 行模板内的手柄元素设 IsHandle="True"。
/// 捕获鼠标在 ListBox 上：行容器随集合 Move 重建，捕获在列表上才能持续跟踪。
/// </summary>
public static class RungDragReorderBehavior
{
    /// <summary>一次拖拽的进行中状态（挂在 ListBox 的私有只读附加属性上，随 ListBox 生命周期存取）。</summary>
    private sealed class DragState
    {
        public LadderRungViewModel? Rung;
        public bool Moved;
    }

    private static readonly DependencyPropertyKey StatePropertyKey =
        DependencyProperty.RegisterAttachedReadOnly(
            "State", typeof(DragState), typeof(RungDragReorderBehavior), new PropertyMetadata(null));

    /// <summary>是否启用拖拽调序（挂在梯级 ListBox 上）。</summary>
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(RungDragReorderBehavior),
            new PropertyMetadata(false, OnEnabledChanged));

    /// <summary>拖拽中按鼠标所在行实时调序（参数 <see cref="RungMove"/>）；序号刷新延迟到结束命令。</summary>
    public static readonly DependencyProperty MoveCommandProperty =
        DependencyProperty.RegisterAttached(
            "MoveCommand", typeof(ICommand), typeof(RungDragReorderBehavior), new PropertyMetadata(null));

    /// <summary>发生过实际调序的拖拽结束时触发（统一重排编号并落盘）。</summary>
    public static readonly DependencyProperty FinishedCommandProperty =
        DependencyProperty.RegisterAttached(
            "FinishedCommand", typeof(ICommand), typeof(RungDragReorderBehavior), new PropertyMetadata(null));

    /// <summary>锁定拖拽（引擎运行中禁拖，绑定 IsEngineRunning）。</summary>
    public static readonly DependencyProperty IsLockedProperty =
        DependencyProperty.RegisterAttached(
            "IsLocked", typeof(bool), typeof(RungDragReorderBehavior), new PropertyMetadata(false));

    /// <summary>行模板手柄标记：按下该元素开始拖拽（勾选框等按钮控件优先保持自身点击语义）。</summary>
    public static readonly DependencyProperty IsHandleProperty =
        DependencyProperty.RegisterAttached(
            "IsHandle", typeof(bool), typeof(RungDragReorderBehavior), new PropertyMetadata(false));

    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);

    public static ICommand? GetMoveCommand(DependencyObject obj) => (ICommand?)obj.GetValue(MoveCommandProperty);
    public static void SetMoveCommand(DependencyObject obj, ICommand? value) => obj.SetValue(MoveCommandProperty, value);

    public static ICommand? GetFinishedCommand(DependencyObject obj) => (ICommand?)obj.GetValue(FinishedCommandProperty);
    public static void SetFinishedCommand(DependencyObject obj, ICommand? value) => obj.SetValue(FinishedCommandProperty, value);

    public static bool GetIsLocked(DependencyObject obj) => (bool)obj.GetValue(IsLockedProperty);
    public static void SetIsLocked(DependencyObject obj, bool value) => obj.SetValue(IsLockedProperty, value);

    public static bool GetIsHandle(DependencyObject obj) => (bool)obj.GetValue(IsHandleProperty);
    public static void SetIsHandle(DependencyObject obj, bool value) => obj.SetValue(IsHandleProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list)
        {
            throw new InvalidOperationException("RungDragReorderBehavior.Enabled 只能挂在 ListBox 上");
        }
        if ((bool)e.NewValue)
        {
            list.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
            list.MouseMove += OnMouseMove;
            list.MouseLeftButtonUp += OnMouseLeftButtonUp;
            list.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnLostMouseCapture));
        }
        else
        {
            list.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
            list.MouseMove -= OnMouseMove;
            list.MouseLeftButtonUp -= OnMouseLeftButtonUp;
            list.RemoveHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnLostMouseCapture));
        }
    }

    /// <summary>按下：沿可视树向上找手柄，找到则捕获鼠标开始拖拽（不选中动作交给 SelectedItem 双向绑定同步）。</summary>
    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        if (GetIsLocked(list)
            || FindHandle(e.OriginalSource as DependencyObject) is not FrameworkElement handle
            || handle.DataContext is not LadderRungViewModel rung)
        {
            return;
        }
        list.SetValue(StatePropertyKey, new DragState { Rung = rung });
        list.SelectedItem = rung;
        list.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>向上查找 IsHandle 元素；遇到按钮类控件（勾选框）立即放弃，保持其自身点击语义。</summary>
    private static DependencyObject? FindHandle(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase)
            {
                return null;
            }
            if (GetIsHandle(source))
            {
                return source;
            }
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : System.Windows.LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    /// <summary>拖拽中：按鼠标所在行实时执行调序命令（容器重建间隙命中不到时保持原位，下一轮重测）。</summary>
    private static void OnMouseMove(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        if (list.GetValue(StatePropertyKey.DependencyProperty) is not DragState state
            || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        int from = list.Items.IndexOf(state.Rung);
        if (from < 0)
        {
            EndDrag(list);
            return;
        }
        int to = from;
        Point pos = e.GetPosition(list);
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
            {
                continue;
            }
            Point topLeft = item.TranslatePoint(default, list);
            if (pos.Y >= topLeft.Y && pos.Y <= topLeft.Y + item.ActualHeight)
            {
                to = i;
                break;
            }
        }
        if (to != from && GetMoveCommand(list) is { } move)
        {
            move.Execute(new RungMove(from, to));
            state.Moved = true;
        }
        e.Handled = true;
    }

    private static void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndDrag((ListBox)sender);

    private static void OnLostMouseCapture(object sender, MouseEventArgs e) => EndDrag((ListBox)sender);

    /// <summary>结束拖拽：清理状态并释放捕获；发生过实际调序才触发结束命令（统一重排编号并落盘）。</summary>
    private static void EndDrag(ListBox list)
    {
        if (list.GetValue(StatePropertyKey.DependencyProperty) is not DragState state)
        {
            return;
        }
        list.SetValue(StatePropertyKey, null);
        if (list.IsMouseCaptured)
        {
            list.ReleaseMouseCapture();
        }
        if (state.Moved)
        {
            GetFinishedCommand(list)?.Execute(null);
        }
    }
}
