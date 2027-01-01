using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PLCSimulator.App.Converters;

/// <summary>
/// 颜色字符串 → 画刷：共享 ViewModel 为避免引用 WPF 类型，把面板指示灯等画刷暴露为
/// 十六进制字符串（如 "#00B84D"），Avalonia 绑定引擎不做隐式 string→IBrush 转换，统一经此转换。
/// 解析结果按字符串缓存，避免轮询刷新时反复分配。
/// </summary>
public sealed class StringToBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, IBrush?> Cache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text || text.Length == 0) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(text, out var cached)) return cached;
            IBrush? parsed;
            try
            {
                parsed = Brush.Parse(text);
            }
            catch
            {
                parsed = null;
            }
            Cache[text] = parsed;
            return parsed;
        }
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
