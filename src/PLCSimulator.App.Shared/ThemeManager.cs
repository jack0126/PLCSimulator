namespace PLCSimulator.App;

/// <summary>主题管理器（共享层）：主题选项/当前态/持久化读取为平台无关逻辑；
/// 资源字典切换经 PlatformApply 钩子由各应用启动时注册平台实现（WPF ResourceDictionary / Avalonia ResourceDictionary）。</summary>
public static class ThemeManager
{
    /// <summary>亮色主题名（对应 Themes/LightTheme.xaml|axaml）。</summary>
    public const string Light = "Light";
    /// <summary>深色主题名（对应 Themes/DarkTheme.xaml|axaml）。</summary>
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

    /// <summary>平台资源字典切换实现（入参为已校验的合法主题名，返回是否替换成功），应用启动最早阶段注册。</summary>
    public static Func<string, bool>? PlatformApply { get; set; }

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

        // 钩子返回替换成功才更新内存状态；未注册或替换失败时保持 Current 与实际 UI 一致
        if (PlatformApply is { } apply && apply(theme)) Current = theme;
    }
}
