using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PLCSimulator.App.ViewModels;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// 梯形图元件拖拽移动附加行为（纯 MVVM）：在触点网格内按住有元件的单元格拖动，
/// 松开时目标格必须为空（且非线圈输出列）才执行移动命令（元件平移，原格清空，不与已有元件交换）。
/// 并联连线格同样可拖动移位（移动语义由 MoveCommand 的 VM 实现承担，编辑不做连通性检查，
/// 违规路线在“启动/保存”前统一校验拦截）。
/// 按下后未超过拖拽阈值不影响双击编辑语义；引擎运行中（IsLocked）禁拖。
/// 开始拖动时把鼠标捕获转移到梯级 ListBox 上以持续跟踪；拖拽期间事件不再经过源单元格按钮，
/// 其双击编辑自然不会触发（拖拽结束释放捕获后，系统层双击配对不受本行为影响）。
/// </summary>
public static class LadderCellDragBehavior
{
    /// <summary>一次拖拽的进行中状态（挂在 ListBox 的私有只读附加属性上，随 ListBox 生命周期存取）。</summary>
    private sealed class DragState
    {
        public required LadderCellViewModel Source;
        public Point Start;
        public bool Dragging;
        public LadderCellViewModel? Over;
    }

    private static readonly DependencyPropertyKey StatePropertyKey =
        DependencyProperty.RegisterAttachedReadOnly(
            "State", typeof(DragState), typeof(LadderCellDragBehavior), new PropertyMetadata(null));

    /// <summary>是否启用元件拖拽移动（挂在梯级 ListBox 上）。</summary>
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(LadderCellDragBehavior),
            new PropertyMetadata(false, OnEnabledChanged));

    /// <summary>拖拽结束落在空单元格时执行移动（参数 <see cref="CellMove"/>）。</summary>
    public static readonly DependencyProperty MoveCommandProperty =
        DependencyProperty.RegisterAttached(
            "MoveCommand", typeof(ICommand), typeof(LadderCellDragBehavior), new PropertyMetadata(null));

    /// <summary>锁定拖拽（引擎运行中禁拖，绑定 IsEngineRunning）。</summary>
    public static readonly DependencyProperty IsLockedProperty =
        DependencyProperty.RegisterAttached(
            "IsLocked", typeof(bool), typeof(LadderCellDragBehavior), new PropertyMetadata(false));

    public static bool GetEnabled(DependencyObject obj) => (bool)obj.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject obj, bool value) => obj.SetValue(EnabledProperty, value);

    public static ICommand? GetMoveCommand(DependencyObject obj) => (ICommand?)obj.GetValue(MoveCommandProperty);
    public static void SetMoveCommand(DependencyObject obj, ICommand? value) => obj.SetValue(MoveCommandProperty, value);

    public static bool GetIsLocked(DependencyObject obj) => (bool)obj.GetValue(IsLockedProperty);
    public static void SetIsLocked(DependencyObject obj, bool value) => obj.SetValue(IsLockedProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list)
        {
            throw new InvalidOperationException("LadderCellDragBehavior.Enabled 只能挂在 ListBox 上");
        }
        if ((bool)e.NewValue)
        {
            list.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
            list.PreviewMouseMove += OnPreviewMouseMove;
            list.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
            list.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnLostMouseCapture));
        }
        else
        {
            list.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
            list.PreviewMouseMove -= OnPreviewMouseMove;
            list.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
            list.RemoveHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnLostMouseCapture));
        }
    }

    /// <summary>按下：命中触点单元格且有元件时记录拖拽候选（不拦截，未拖动时保持双击编辑）。</summary>
    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        // 新按下先清理上一轮可能残留的候选状态（如双击打开的模态对话框吞掉了对应抬起），
        // 避免残留状态在下一次“未命中格按下 + 移动越阈值”时被当作拖拽源而意外移动元件。
        if (list.GetValue(StatePropertyKey.DependencyProperty) is DragState stale)
        {
            Cancel(list, stale);
        }
        if (GetIsLocked(list)
            || FindCell(e.OriginalSource as DependencyObject, list) is not { } cell
            || cell.IsOutput || cell.IsEmpty)
        {
            return;
        }
        list.SetValue(StatePropertyKey, new DragState { Source = cell, Start = e.GetPosition(list) });
    }

    /// <summary>移动：超过拖拽阈值后开始拖拽（转移捕获、换全局光标），拖拽中实时探测落点并高亮合法空格。</summary>
    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        if (list.GetValue(StatePropertyKey.DependencyProperty) is not DragState state)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            Cancel(list, state);
            return;
        }
        Point pos = e.GetPosition(list);
        if (!state.Dragging)
        {
            double dx = Math.Abs(pos.X - state.Start.X);
            double dy = Math.Abs(pos.Y - state.Start.Y);
            if (dx < SystemParameters.MinimumHorizontalDragDistance
                && dy < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            state.Dragging = true;
            list.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeAll;
        }
        e.Handled = true;
        UpdateOver(list, state, pos);
    }

    /// <summary>抬起：普通点击直接放行（编辑窗口由双击触发，与本行为无关）；拖拽结束时目标格为空才执行移动命令。</summary>
    private static void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        if (list.GetValue(StatePropertyKey.DependencyProperty) is not DragState state)
        {
            return;
        }
        if (!state.Dragging)
        {
            list.SetValue(StatePropertyKey, null);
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

    /// <summary>捕获丢失（拖拽被系统中断）：仅清理，不执行移动。
    /// 开始拖拽时把捕获从源按钮转移到 ListBox 会让按钮触发 LostMouseCapture 并冒泡上来，
    /// 那是拖拽正常启动的一部分，必须只处理 ListBox 自身失去捕获的情况。</summary>
    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        var list = (ListBox)sender;
        if (ReferenceEquals(e.OriginalSource, list)
            && list.GetValue(StatePropertyKey.DependencyProperty) is DragState state)
        {
            Cancel(list, state);
        }
    }

    /// <summary>清理拖拽状态：清落点高亮；已开始拖拽才释放捕获与全局光标。</summary>
    private static void Cancel(ListBox list, DragState state)
    {
        list.SetValue(StatePropertyKey, null);
        if (state.Over is { } over)
        {
            over.IsDragOver = false;
            state.Over = null;
        }
        if (state.Dragging)
        {
            if (list.IsMouseCaptured)
            {
                list.ReleaseMouseCapture();
            }
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>探测鼠标所在单元格：合法落点（非线圈、非源格、空槽）高亮，非法则取消高亮。</summary>
    private static void UpdateOver(ListBox list, DragState state, Point pos)
    {
        LadderCellViewModel? over = FindCellAt(list, pos);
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

    /// <summary>在 ListBox 坐标处命中测试并向上找单元格按钮。</summary>
    private static LadderCellViewModel? FindCellAt(ListBox list, Point pos)
        => FindCell(VisualTreeHelper.HitTest(list, pos)?.VisualHit, list);

    /// <summary>沿可视树向上查找 DataContext 为单元格 VM 的按钮，到 list 为止。</summary>
    private static LadderCellViewModel? FindCell(DependencyObject? source, ListBox list)
    {
        while (source is not null && !ReferenceEquals(source, list))
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase
                {
                    DataContext: LadderCellViewModel cell
                })
            {
                return cell;
            }
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : System.Windows.LogicalTreeHelper.GetParent(source);
        }
        return null;
    }
}
