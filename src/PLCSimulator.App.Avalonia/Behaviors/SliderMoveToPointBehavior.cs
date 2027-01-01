using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PLCSimulator.App.Behaviors;

/// <summary>
/// WPF Slider.IsMoveToPointEnabled 的等效实现（Avalonia 无该属性）：点击轨道时滑块中心跳到触点位置。
/// 隧道 PointerPressed 拦截（先于轨道翻页按钮），按触点在轨道内的比例换算目标值；
/// 数值方向由 DecreaseButton（低值区）相对滑块的位置推断，不依赖 IsDirectionReversed 语义。
/// </summary>
public sealed class SliderMoveToPointBehavior
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<SliderMoveToPointBehavior, Slider, bool>("Enabled");

    public static bool GetEnabled(Slider slider) => slider.GetValue(EnabledProperty);
    public static void SetEnabled(Slider slider, bool value) => slider.SetValue(EnabledProperty, value);

    static SliderMoveToPointBehavior()
    {
        EnabledProperty.Changed.AddClassHandler<Slider>(OnEnabledChanged);
    }

    private static void OnEnabledChanged(Slider slider, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            slider.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed,
                RoutingStrategies.Tunnel, handledEventsToo: true);
        else
            slider.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Slider slider) return;
        // 直接按在滑块上：交给原生拖动逻辑
        for (Visual? v = e.Source as Visual; v is not null && v != slider; v = v.GetVisualParent())
        {
            if (v is Thumb) return;
        }

        Track? track = slider.FindDescendantOfType<Track>();
        Thumb? thumb = slider.FindDescendantOfType<Thumb>();
        RepeatButton? decrease = slider.FindDescendantOfType<RepeatButton>();
        if (track is null || thumb is null || decrease is null) return;

        // 滑块中心在轨道内的可达区间：两端各缩进半个滑块高度
        double top = thumb.Bounds.Height / 2;
        double bottom = track.Bounds.Height - thumb.Bounds.Height / 2;
        if (bottom - top <= 0) return;

        double y = e.GetPosition(track).Y;
        double ratio = Math.Clamp((y - top) / (bottom - top), 0, 1);

        // 低值区（DecreaseButton）位于滑块下方 → 最小值在底部（同 WPF 竖向滑块）
        Point thumbCenter = thumb.TranslatePoint(
            new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), track) ?? default;
        Point decreaseCenter = decrease.TranslatePoint(
            new Point(decrease.Bounds.Width / 2, decrease.Bounds.Height / 2), track) ?? default;
        bool minAtBottom = decreaseCenter.Y > thumbCenter.Y;

        double span = slider.Maximum - slider.Minimum;
        slider.Value = minAtBottom
            ? slider.Maximum - ratio * span
            : slider.Minimum + ratio * span;
        e.Handled = true;
    }
}
