using System.Globalization;
using Avalonia.Data.Converters;

namespace PLCSimulator.App.Converters;

/// <summary>主题名（VM 的 SelectedTheme 字符串）↔ ThemeManager.Options 选项对象双向转换，
/// 替代 WPF ComboBox 的 SelectedValuePath="Name" + SelectedValue 绑定。</summary>
public sealed class ThemeNameOptionConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => ThemeManager.Options.FirstOrDefault(o => o.Name == value as string) ?? ThemeManager.Options[0];

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value as ThemeManager.ThemeOption)?.Name ?? ThemeManager.Current;
}
