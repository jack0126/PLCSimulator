using System.IO;
using System.Text.Json;

namespace PLCSimulator.App;

/// <summary>连接与串口设置持久化（%AppData%\PLCSimulator\settings.json），惯例与 ThemeManager 一致。</summary>
public static class SettingsStore
{
    private static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator");
    private static readonly string ConfigFile = Path.Combine(ConfigDir, "settings.json");

    /// <summary>settings.json 文档对象：全部持久化字段的聚合（新增字段给默认值即可向后兼容）。</summary>
    public sealed class Settings
    {
        /// <summary>主题名（Light/Dark），原 theme.txt 内容已并入此处。</summary>
        public string Theme { get; set; } = ThemeManager.Light;
        /// <summary>TCP 监听端口文本（配置页输入框原样存储）。</summary>
        public string PortText { get; set; } = "502";
        /// <summary>TCP 是否仅监听本机（取消后监听 0.0.0.0，局域网可接入）。</summary>
        public bool ListenLocalOnly { get; set; } = true;
        /// <summary>RTU 串口服务是否启用（随主“启动/停止”联动）。</summary>
        public bool RtuEnabled { get; set; }
        /// <summary>梯形图扫描是否启用（随主“启动/停止”联动）。</summary>
        public bool LadderEnabled { get; set; } = true;
        /// <summary>MCP 服务是否启用（随主“启动/停止”联动）。</summary>
        public bool McpEnabled { get; set; }
        /// <summary>MCP 是否仅监听本机（取消后局域网可接入）。</summary>
        public bool McpListenLocalOnly { get; set; } = true;

        /// <summary>底部日志区是否收起（false=展开，默认）。</summary>
        public bool LogCollapsed { get; set; }
        /// <summary>RTU 上次选用的串口名；null 表示未选。</summary>
        public string? SelectedComPort { get; set; }
        /// <summary>RTU 上次选用的波特率。</summary>
        public int SelectedBaudRate { get; set; } = 9600;
        /// <summary>RTU 上次选用的数据位。</summary>
        public int SelectedDataBits { get; set; } = 8;
        /// <summary>RTU 上次选用的校验位文本（None/Odd/Even/Mark/Space）。</summary>
        public string SelectedParity { get; set; } = "None";
        /// <summary>RTU 上次选用的停止位文本（1/1.5/2）。</summary>
        public string SelectedStopBits { get; set; } = "1";

        /// <summary>面板点位配置（原 panel.json 内容，已合并入 settings.json）。</summary>
        public PanelConfig? Panel { get; set; }
    }

    /// <summary>面板点位数量与标签配置。</summary>
    public sealed class PanelConfig
    {
        /// <summary>X 输入区可见点位数（X00 起）。</summary>
        public int InputCount { get; set; } = 12;
        /// <summary>Y 输出区可见点位数（Y00 起）。</summary>
        public int OutputCount { get; set; } = 12;
        /// <summary>IR 输入寄存器可见数量（IR00 起）。</summary>
        public int IrCount { get; set; } = 8;
        /// <summary>HR 保持寄存器可见数量（HR00 起）。</summary>
        public int HrCount { get; set; } = 8;
        /// <summary>X 点位别名列表（按点位序对齐，缺项或空串表示无别名）。</summary>
        public List<string> XLabels { get; set; } = [];
        /// <summary>Y 点位别名列表（按点位序对齐，缺项或空串表示无别名）。</summary>
        public List<string> YLabels { get; set; } = [];
    }

    /// <summary>读取上次保存的设置；文件缺失或损坏时返回 null（使用默认值）。</summary>
    public static Settings? Load()
    {
        try
        {
            if (File.Exists(ConfigFile))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(ConfigFile));
            }
        }
        catch
        {
            // 配置读取失败时使用默认值
        }
        return null;
    }

    /// <summary>保存设置：先写临时文件再原子替换，避免崩溃/断电留下半截 JSON；写盘失败不影响本次会话。</summary>
    public static void Save(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            string temp = ConfigFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, ConfigFile, overwrite: true);
        }
        catch
        {
            // 持久化失败忽略
        }
    }
}
