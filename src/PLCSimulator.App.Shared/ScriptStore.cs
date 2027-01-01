using System.IO;

namespace PLCSimulator.App;

/// <summary>Lua 脚本文件持久化（单文件：%AppData%\PLCSimulator\scripts.lua，启动时自动载入）。</summary>
public static class ScriptStore
{
    private static readonly string ScriptPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PLCSimulator", "scripts.lua");

    /// <summary>脚本文件完整路径（提示用）。</summary>
    public static string FilePath => ScriptPath;

    /// <summary>读取脚本代码；文件不存在返回 null；读取失败（无权限等）返回 null。</summary>
    public static string? Load()
    {
        try
        {
            return File.Exists(ScriptPath) ? File.ReadAllText(ScriptPath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>写入脚本代码（目录不存在时创建）：先写临时文件再原子替换，避免崩溃/断电留下半截文件；失败返回错误描述，不抛异常。</summary>
    public static string? Save(string code)
    {
        string temp = ScriptPath + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(ScriptPath)!);
            File.WriteAllText(temp, code);
            File.Move(temp, ScriptPath, overwrite: true);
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
}
