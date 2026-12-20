using System.IO;

namespace PLCSimulator.App;

/// <summary>梯形图集合文件持久化（%AppData%\PLCSimulator\Ladders\<集合名>.xml，每个集合一个文件）。</summary>
public static class LadderStore
{
    private static readonly string LadderDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "Ladders");

    /// <summary>集合文件目录（保存/打开对话框的默认目录）。</summary>
    public static string Folder => LadderDir;

    /// <summary>目录下全部 XML 文件路径（按名称排序）。</summary>
    public static string[] EnumerateFiles()
        => System.IO.Directory.Exists(LadderDir)
            ? [.. new DirectoryInfo(LadderDir).GetFiles("*.xml")
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Select(f => f.FullName)]
            : [];

    /// <summary>集合名 → 文件名（无扩展名，非法字符替换为下划线）；结果为空返回 null。</summary>
    public static string? ToFileName(string name)
    {
        string safe = string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return safe.Length > 0 ? safe : null;
    }

    /// <summary>写入 <文件名>.xml（目录不存在时创建）：先写临时文件再原子替换，避免崩溃/断电留下半截文件；失败返回错误描述，不抛异常。</summary>
    public static string? Save(string fileName, string xml)
    {
        string target = Path.Combine(LadderDir, fileName + ".xml");
        string temp = target + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(LadderDir);
            File.WriteAllText(temp, xml);
            File.Move(temp, target, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception)
            {
                // 临时文件清理失败不影响错误上报
            }
            return ex.Message;
        }
    }

    /// <summary>删除对应文件（不存在时静默忽略）；失败返回错误描述，不抛异常。</summary>
    public static string? Delete(string fileName)
    {
        try
        {
            string path = Path.Combine(LadderDir, fileName + ".xml");
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
