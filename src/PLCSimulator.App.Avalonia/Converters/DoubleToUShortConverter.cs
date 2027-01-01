using System.Globalization;
using Avalonia.Data.Converters;

namespace PLCSimulator.App.Converters;

/// <summary>
/// double ↔ ushort：Avalonia 绑定引擎不做数值类型隐式转换，
/// 竖向滑块（Value 为 double）与面板寄存器 SliderValue（ushort）双向绑定经此桥接。
/// </summary>
public sealed class DoubleToUShortConverter : IValueConverter
{
    // Convert：源 SliderValue(ushort) → 目标 Slider.Value(double)，显示方向
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is IConvertible c ? c.ToDouble(culture) : 0d;

    // ConvertBack：滑块拖动值(double) → 源 SliderValue(ushort)，四舍五入并钳制到 0~65535
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is double d ? (ushort)Math.Clamp(Math.Round(d), 0, ushort.MaxValue) : (ushort)0;
}
