using System.Windows;

namespace PLCSimulator.App;

/// <summary>主题管理器：加载/切换 Light/Dark 主题资源并持久化选择。</summary>
public static class ThemeManager
{
    /// <summary>亮色主题名（对应 Themes/LightTheme.xaml）。</summary>
    public const string Light = "Light";
    /// <summary>深色主题名（对应 Themes/DarkTheme.xaml）。</summary>
    public const string Dark = "Dark";

    /// <summary>主题选项（名称 + 显示文案）。ToString 返回显示文案，作为下拉框选区回退渲染。</summary>
    public sealed record ThemeOption(string Name, string Display)
    {
        public override string ToString() => Display;
    }

    /// <summary>主题名与显示文案的唯一来源，UI 直接绑定，避免 XAML 重复字面量。</summary>
    public static readonly IReadOnlyList<ThemeOption> Options = new[]
    {
        new ThemeOption(Light, "亮色主题"),
        new ThemeOption(Dark, "深色主题"),
    };

    /// <summary>当前生效的主题名（取自 Options）。</summary>
    public static string Current { get; private set; } = Light;

    /// <summary>读取上次保存的主题并应用（应在主窗口创建前调用）。持久化在 settings.json 的 Theme 节；Load 失败已在内部吞异常返回 null，直接回退默认。</summary>
    public static void ApplySaved()
    {
        string theme = Light;
        SettingsStore.Settings? settings = SettingsStore.Load();
        // 以 Options 为合法主题唯一来源，未登记的保存值回退默认
        if (settings is not null && Options.Any(o => o.Name == settings.Theme)) theme = settings.Theme;
        Apply(theme);
    }

    /// <summary>运行时切换主题（依赖 DynamicResource，立即生效，无需重启）。持久化由调用方经 SaveSettings 写入 settings.json。</summary>
    public static void Apply(string theme)
    {
        // Options 是合法主题集合的唯一声明处；未知名称回退默认亮色
        if (!Options.Any(o => o.Name == theme)) theme = Light;

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/Themes/{theme}Theme.xaml", UriKind.Absolute);
        var themeDict = new ResourceDictionary { Source = uri };

        // 移除旧主题字典后插入到最前，保证 Controls.xaml 中的样式引用主题画笔
        for (int i = dictionaries.Count - 1; i >= 0; i--)
        {
            var src = dictionaries[i].Source?.OriginalString ?? "";
            if (src.Contains("/Themes/LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("/Themes/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries.RemoveAt(i);
            }
        }
        dictionaries.Insert(0, themeDict);

        // 替换成功后才更新内存状态，避免异常时 Current 与实际 UI 不一致
        Current = theme;
    }
}
