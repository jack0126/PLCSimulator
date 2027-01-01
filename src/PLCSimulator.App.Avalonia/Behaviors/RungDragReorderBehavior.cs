using System.Runtime.CompilerServices;
using System.Windows.Input;
using PLCSimulator.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// 梯级拖拽调序附加行为（Avalonia 版，语义与 WPF 版一致）：把指针事件翻译成视图模型命令。
/// 用法：梯级 ListBox 设 Enabled="True"，绑定 MoveCommand/FinishedCommand 与 IsLocked；
/// 行模板内的手柄元素设 IsHandle="True"。捕获指针在 ListBox 上：行容器随集合 Move 重建，
/// 捕获在列表上才能持续跟踪。
/// （Avalonia 的 RegisterAttached 要求宿主类型非静态，故为 sealed 类。）
/// </summary>
public sealed class RungDragReorderBehavior
{
    private RungDragReorderBehavior() { }

    private sealed class DragState
    {
        public LadderRungViewModel? Rung;
        public bool Moved;
        public IPointer? Pointer;
    }

    private static readonly ConditionalWeakTable<ListBox, DragState> States = new();

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<RungDragReorderBehavior, ListBox, bool>("Enabled", false);

    public static bool GetEnabled(ListBox obj) => obj.GetValue(EnabledProperty);
    public static void SetEnabled(ListBox obj, bool value) => obj.SetValue(EnabledProperty, value);

    /// <summary>拖拽中按鼠标所在行实时调序（参数 <see cref="RungMove"/>）；序号刷新延迟到结束命令。</summary>
    public static readonly AttachedProperty<ICommand?> MoveCommandProperty =
        AvaloniaProperty.RegisterAttached<RungDragReorderBehavior, ListBox, ICommand?>("MoveCommand");

    public static ICommand? GetMoveCommand(ListBox obj) => obj.GetValue(MoveCommandProperty);
    public static void SetMoveCommand(ListBox obj, ICommand? value) => obj.SetValue(MoveCommandProperty, value);

    /// <summary>发生过实际调序的拖拽结束时触发（统一重排编号并落盘）。</summary>
    public static readonly AttachedProperty<ICommand?> FinishedCommandProperty =
        AvaloniaProperty.RegisterAttached<RungDragReorderBehavior, ListBox, ICommand?>("FinishedCommand");

    public static ICommand? GetFinishedCommand(ListBox obj) => obj.GetValue(FinishedCommandProperty);
    public static void SetFinishedCommand(ListBox obj, ICommand? value) => obj.SetValue(FinishedCommandProperty, value);

    /// <summary>锁定拖拽（引擎运行中禁拖，绑定 IsEngineRunning）。</summary>
    public static readonly AttachedProperty<bool> IsLockedProperty =
        AvaloniaProperty.RegisterAttached<RungDragReorderBehavior, ListBox, bool>("IsLocked", false);

    public static bool GetIsLocked(ListBox obj) => obj.GetValue(IsLockedProperty);
    public static void SetIsLocked(ListBox obj, bool value) => obj.SetValue(IsLockedProperty, value);

    /// <summary>行模板手柄标记：按下该元素开始拖拽（勾选框等按钮控件优先保持自身点击语义）。</summary>
    public static readonly AttachedProperty<bool> IsHandleProperty =
        AvaloniaProperty.RegisterAttached<RungDragReorderBehavior, Control, bool>("IsHandle", false);

    public static bool GetIsHandle(Control obj) => obj.GetValue(IsHandleProperty);
    public static void SetIsHandle(Control obj, bool value) => obj.SetValue(IsHandleProperty, value);

    static RungDragReorderBehavior()
    {
        EnabledProperty.Changed.AddClassHandler<ListBox>(OnEnabledChanged);
    }

    private static void OnEnabledChanged(ListBox list, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            list.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            list.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble);
            list.AddHandler(InputElement.PointerCaptureLostEvent, OnLostPointerCapture);
        }
        else
        {
            list.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            list.RemoveHandler(InputElement.PointerMovedEvent, OnPointerMoved);
            list.RemoveHandler(InputElement.PointerReleasedEvent, OnPointerReleased);
            list.RemoveHandler(InputElement.PointerCaptureLostEvent, OnLostPointerCapture);
        }
    }

    /// <summary>按下：沿可视树向上找手柄，找到则捕获指针开始拖拽（选中动作交给 SelectedItem 双向绑定同步）。</summary>
    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var list = (ListBox)sender!;
        if (GetIsLocked(list)
            || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed
            || FindHandle(e.Source as Visual) is not { } handle
            || handle.DataContext is not LadderRungViewModel rung)
        {
            return;
        }
        // 前次拖拽未清理完（如第二指针并发按下）时先结束旧拖拽，避免 Add 重复键抛异常
        if (States.TryGetValue(list, out _))
        {
            EndDrag(list);
        }
        States.Add(list, new DragState { Rung = rung, Pointer = e.Pointer });
        list.SelectedItem = rung;
        e.Pointer.Capture(list);
        e.Handled = true;
    }

    /// <summary>向上查找 IsHandle 元素（到列表为止）；遇到按钮类控件（勾选框）立即放弃，保持其自身点击语义。</summary>
    private static Control? FindHandle(Visual? source)
    {
        while (source is not null and not ListBox)
        {
            if (source is Button)
            {
                return null;
            }
            if (source is Control control && GetIsHandle(control))
            {
                return control;
            }
            source = source.GetVisualParent();
        }
        return null;
    }

    /// <summary>拖拽中：按鼠标所在行实时执行调序命令（容器重建间隙命中不到时保持原位，下一轮重测）。</summary>
    private static void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var list = (ListBox)sender!;
        if (!States.TryGetValue(list, out var state)
            || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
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
        double y = e.GetPosition(list).Y;
        for (int i = 0; i < list.Items.Count; i++)
        {
            if (list.ContainerFromIndex(i) is not ListBoxItem item)
            {
                continue;
            }
            Point? topLeft = item.TranslatePoint(default, list);
            if (topLeft is null)
            {
                continue;
            }
            if (y >= topLeft.Value.Y && y <= topLeft.Value.Y + item.Bounds.Height)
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

    private static void OnPointerReleased(object? sender, PointerReleasedEventArgs e) => EndDrag((ListBox)sender!);

    private static void OnLostPointerCapture(object? sender, PointerCaptureLostEventArgs e) => EndDrag((ListBox)sender!);

    /// <summary>结束拖拽：清理状态并释放捕获；发生过实际调序才触发结束命令（统一重排编号并落盘）。</summary>
    private static void EndDrag(ListBox list)
    {
        if (!States.TryGetValue(list, out var state))
        {
            return;
        }
        States.Remove(list);
        if (ReferenceEquals(state.Pointer?.Captured, list))
        {
            state.Pointer?.Capture(null);
        }
        if (state.Moved)
        {
            GetFinishedCommand(list)?.Execute(null);
        }
    }
}
