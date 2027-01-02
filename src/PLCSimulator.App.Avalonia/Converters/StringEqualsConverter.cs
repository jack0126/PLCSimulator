using System.Globalization;
using Avalonia.Data.Converters;

namespace PLCSimulator.App.Converters;

/// <summary>字符串相等比较（ConverterParameter 为目标值）：替代 WPF DataTrigger 的值匹配，
/// 结果驱动 Classes（如日志方向徽章 TX 着色、协议卡片按 CommMode 枚举显隐）与 IsVisible。
/// 用 ToString 而非 as string：WPF DataTrigger 会把字符串 Value 转成属性类型比较，
/// 枚举属性（如 CommMode）同样按名称匹配，Avalonia 无类型转换需在此对齐语义。
/// Invert=true 时反转结果（相等 false）；一个转换器实例只对应一种方向，
/// 反向用法需在资源字典中另声明一个实例。</summary>
public sealed class StringEqualsConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var equals = string.Equals(value?.ToString(), parameter as string, StringComparison.Ordinal);
        return Invert ? !equals : equals;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
