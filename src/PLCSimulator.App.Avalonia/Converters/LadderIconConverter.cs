using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace PLCSimulator.App.Converters;

/// <summary>图标资源键（LadderIcon.*，几何定义在 Themes/LadderIcons.axaml）→ Geometry 资源；
/// 空键（比较运算符等无图标选项）或键缺失返回 null，Path 不渲染。</summary>
public sealed class LadderIconConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string { Length: > 0 } key) return null;
        if (Application.Current is { } app && app.TryFindResource(key, out object? resource)) return resource;
        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
