using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PLCSimulator.App.Converters;

/// <summary>字符串相等 → Visibility（默认：相等 Visible，否则 Collapsed），ConverterParameter 为目标值。
/// 用 ToString 比较：对齐 WPF DataTrigger 把字符串 Value 转成属性类型的匹配语义，枚举属性同样按名称命中。
/// 替代"绑定值等于 X 则显示"的逐个 DataTrigger 样式块（如底部日志卡片切换）。
/// Invert=true 时反转结果（相等 Collapsed，不等 Visible）；一个转换器实例只对应一种方向，
/// 反向用法需在资源字典中另声明一个实例（如 x:Key="EqVisInv"）。</summary>
public sealed class EqualsToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var visible = string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);
        if (Invert)
            visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
