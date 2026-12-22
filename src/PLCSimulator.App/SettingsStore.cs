using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace PLCSimulator.App;

/// <summary>连接与串口设置持久化（%AppData%\PLCSimulator\settings.json），惯例与 ThemeManager 一致。</summary>
public static class SettingsStore
{
    private static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator");
    private static readonly string ConfigFile = Path.Combine(ConfigDir, "settings.json");

    /// <summary>导入暂存目录名：导入的 zip 先解压到此处，下次启动时整体替换配置目录内容。</summary>
    public const string PendingImportDirName = "_will_be_import_settings_";

    /// <summary>启动时应用待导入设置：暂存目录存在则用其内容整体替换配置目录内容后删除暂存目录（失败时保留暂存目录下次重试）。</summary>
    public static void ApplyPendingImport()
    {
        try
        {
            string pending = Path.Combine(ConfigDir, PendingImportDirName);
            if (!Directory.Exists(pending))
            {
                return;
            }
            // 清空配置目录下除暂存目录外的全部内容，再把暂存目录内容移入
            foreach (string child in Directory.EnumerateFileSystemEntries(ConfigDir))
            {
                if (string.Equals(child, pending, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (Directory.Exists(child))
                {
                    Directory.Delete(child, recursive: true);
                }
                else
                {
                    File.Delete(child);
                }
            }
            foreach (string child in Directory.EnumerateFileSystemEntries(pending))
            {
                Directory.Move(child, Path.Combine(ConfigDir, Path.GetFileName(child)));
            }
            Directory.Delete(pending);
        }
        catch
        {
            // 应用失败忽略：暂存目录保留，下次启动重试
        }
    }

    /// <summary>导出配置：把 settings.json 与 Ladders 目录写入目标 zip（顶层同名条目，磁盘上不存在对应内容时跳过）。</summary>
    public static void ExportToZip(string zipPath)
    {
        using ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        if (File.Exists(ConfigFile))
        {
            zip.CreateEntryFromFile(ConfigFile, "settings.json", CompressionLevel.Optimal);
        }
        string laddersDir = LadderStore.Folder;
        if (Directory.Exists(laddersDir))
        {
            foreach (string file in Directory.EnumerateFiles(laddersDir, "*", SearchOption.AllDirectories))
            {
                string entryName = "Ladders/" + Path.GetRelativePath(laddersDir, file).Replace('\\', '/');
                zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
            }
        }
    }

    /// <summary>导入配置：校验 zip 至少含 settings.json 或 Ladders/ 前缀条目，然后整包解压到配置目录下的暂存目录
    /// （%AppData%\PLCSimulator\_will_be_import_settings_），实际替换在下一次启动时进行；暂存目录已存在时先删除重建。</summary>
    public static void ImportFromZip(string zipPath)
    {
        using (ZipArchive zip = ZipFile.OpenRead(zipPath))
        {
            bool hasContent = zip.GetEntry("settings.json") is not null
                || zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith("Ladders/", StringComparison.OrdinalIgnoreCase));
            if (!hasContent)
            {
                throw new InvalidDataException("压缩包中未找到 settings.json 或 Ladders 目录");
            }
            string pendingDir = Path.Combine(ConfigDir, PendingImportDirName);
            Directory.CreateDirectory(ConfigDir);
            // 暂存目录已存在时整个删除，再重新建目录后导入，避免旧暂存内容残留
            if (Directory.Exists(pendingDir))
            {
                Directory.Delete(pendingDir, recursive: true);
            }
            Directory.CreateDirectory(pendingDir);
            // ExtractToDirectory 对逃逸路径（zip-slip）条目做防护，不写入暂存目录之外
            zip.ExtractToDirectory(pendingDir, overwriteFiles: true);
        }
    }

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

        /// <summary>梯形图 保存/载入 XML 对话框上次使用的目录；null 表示未记录（首次默认"文档"目录）。</summary>
        public string? LadderDialogDir { get; set; }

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
