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
/// 梯形图元件拖拽移动附加行为（Avalonia 版，语义与 WPF 版一致）：在触点网格内按住有元件的
/// 单元格拖动，松开时目标格必须为空（且非线圈输出列）才执行移动命令。
/// Avalonia 差异：无 Mouse.OverrideCursor，拖拽期间给 ListBox 加 dragging 类，
/// 由视图样式把行内按钮光标统一覆盖为 SizeAll；命中测试用 Visual.InputHitTest。
/// （Avalonia 的 RegisterAttached 要求宿主类型非静态，故为 sealed 类。）
/// </summary>
public sealed class LadderCellDragBehavior
{
    private LadderCellDragBehavior() { }

    /// <summary>一次拖拽的进行中状态（按 ListBox 弱引用存取，随控件生命周期回收）。</summary>
    private sealed class DragState
    {
        public required LadderCellViewModel Source;
        public Point Start;
        public bool Dragging;
        public LadderCellViewModel? Over;
        public IPointer? Pointer;    }

    private static readonly ConditionalWeakTable<ListBox, DragState> States = new();

    /// <summary>拖拽启动阈值（Avalonia 无 SystemParameters.Minimum*DragDistance，取 4px 等效手感）。</summary>
    private const double DragThreshold = 4;

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<LadderCellDragBehavior, ListBox, bool>("Enabled", false);

    public static bool GetEnabled(ListBox obj) => obj.GetValue(EnabledProperty);
    public static void SetEnabled(ListBox obj, bool value) => obj.SetValue(EnabledProperty, value);

    /// <summary>拖拽结束落在空单元格时执行移动（参数 <see cref="CellMove"/>）。</summary>
    public static readonly AttachedProperty<ICommand?> MoveCommandProperty =
        AvaloniaProperty.RegisterAttached<LadderCellDragBehavior, ListBox, ICommand?>("MoveCommand");

    public static ICommand? GetMoveCommand(ListBox obj) => obj.GetValue(MoveCommandProperty);
    public static void SetMoveCommand(ListBox obj, ICommand? value) => obj.SetValue(MoveCommandProperty, value);

    /// <summary>锁定拖拽（引擎运行中禁拖，绑定 IsEngineRunning）。</summary>
    public static readonly AttachedProperty<bool> IsLockedProperty =
        AvaloniaProperty.RegisterAttached<LadderCellDragBehavior, ListBox, bool>("IsLocked", false);

    public static bool GetIsLocked(ListBox obj) => obj.GetValue(IsLockedProperty);
    public static void SetIsLocked(ListBox obj, bool value) => obj.SetValue(IsLockedProperty, value);

    static LadderCellDragBehavior()
    {
        EnabledProperty.Changed.AddClassHandler<ListBox>(OnEnabledChanged);
    }

    private static void OnEnabledChanged(ListBox list, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            list.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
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

    /// <summary>按下：命中触点单元格且有元件时记录拖拽候选（不拦截，未拖动时保持双击编辑）。</summary>
    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var list = (ListBox)sender!;
        // 新按下先清理上一轮可能残留的候选状态，避免残留状态被当作拖拽源而意外移动元件
        if (States.TryGetValue(list, out var stale))
        {
            Cancel(list, stale);
        }
        if (GetIsLocked(list)
            || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed
            || FindCell(e.Source as Visual, list) is not { } cell
            || cell.IsOutput || cell.IsEmpty)
        {
            return;
        }
        States.Add(list, new DragState { Source = cell, Start = e.GetPosition(list) });
    }

    /// <summary>移动：超过拖拽阈值后开始拖拽（捕获指针、覆盖光标），拖拽中实时探测落点并高亮合法空格。</summary>
    private static void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var list = (ListBox)sender!;
        if (!States.TryGetValue(list, out var state))
        {
            return;
        }
        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed)
        {
            Cancel(list, state);
            return;
        }
        Point pos = e.GetPosition(list);
        if (!state.Dragging)
        {
            double dx = Math.Abs(pos.X - state.Start.X);
            double dy = Math.Abs(pos.Y - state.Start.Y);
            if (dx < DragThreshold && dy < DragThreshold)
            {
                return;
            }
            state.Dragging = true;
            state.Pointer = e.Pointer;
            e.Pointer.Capture(list);
            list.Classes.Add("dragging");
        }
        e.Handled = true;
        UpdateOver(list, state, pos);
    }

    /// <summary>抬起：普通点击直接放行；拖拽结束时目标格为空才执行移动命令。</summary>
    private static void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var list = (ListBox)sender!;
        if (!States.TryGetValue(list, out var state))
        {
            return;
        }
        if (!state.Dragging)
        {
            States.Remove(list);
            return;
        }
        LadderCellViewModel? over = state.Over;
        LadderCellViewModel source = state.Source;
        Cancel(list, state);
        e.Handled = true;
        if (over is not null && over.IsEmpty)
        {
            GetMoveCommand(list)?.Execute(new CellMove(source, over));
        }
    }

    /// <summary>捕获丢失（拖拽被系统中断）：仅清理，不执行移动；只处理 ListBox 自身失去捕获。</summary>
    private static void OnLostPointerCapture(object? sender, PointerCaptureLostEventArgs e)
    {
        var list = (ListBox)sender!;
        if (ReferenceEquals(e.Source, list)
            && States.TryGetValue(list, out var state))
        {
            Cancel(list, state);
        }
    }

    /// <summary>清理拖拽状态：清落点高亮；已开始拖拽才释放捕获与光标覆盖。</summary>
    private static void Cancel(ListBox list, DragState state)
    {
        States.Remove(list);
        if (state.Over is { } over)
        {
            over.IsDragOver = false;
            state.Over = null;
        }
        if (state.Dragging)
        {
            if (ReferenceEquals(state.Pointer?.Captured, list))
            {
                state.Pointer?.Capture(null);
            }
            list.Classes.Remove("dragging");
        }
    }

    /// <summary>探测鼠标所在单元格：合法落点（非线圈、非源格、空槽）高亮，非法则取消高亮。</summary>
    private static void UpdateOver(ListBox list, DragState state, Point pos)
    {
        LadderCellViewModel? over = FindCell(list.InputHitTest(pos) as Visual, list);
        if (over is null || over.IsOutput || !over.IsEmpty || ReferenceEquals(over, state.Source))
        {
            over = null;
        }
        if (ReferenceEquals(over, state.Over))
        {
            return;
        }
        if (state.Over is { } prev)
        {
            prev.IsDragOver = false;
        }
        state.Over = over;
        if (over is not null)
        {
            over.IsDragOver = true;
        }
    }

    /// <summary>沿可视树向上查找 DataContext 为单元格 VM 的按钮，到 list 为止。</summary>
    private static LadderCellViewModel? FindCell(Visual? source, ListBox list)
    {
        while (source is not null && !ReferenceEquals(source, list))
        {
            if (source is Button { DataContext: LadderCellViewModel cell })
            {
                return cell;
            }
            source = source.GetVisualParent();
        }
        return null;
    }
}
