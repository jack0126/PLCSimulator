using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PLCSimulator.App.Converters;

/// <summary>图标资源键（LadderIcon.*，几何定义在 Themes/LadderIcons.xaml）→ Geometry 资源；
/// 空键（比较运算符等无图标选项）或键缺失返回 null，Path 不渲染。</summary>
public sealed class LadderIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string { Length: > 0 } key ? Application.Current.TryFindResource(key) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
