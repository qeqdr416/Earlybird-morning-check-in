using System.IO;

namespace EarlyBird.App;

/// <summary>
/// 用户数据根目录（shell.json / error.log / WebView2 的 localStorage 都在这里面）：
/// 优先放在发行版文件夹（exe 旁的 UserData\），数据跟着程序走 ——
/// 整个发布文件夹拷走即完成备份与迁移，删掉文件夹即恢复出厂。
/// exe 旁不可写（如放进 Program Files / 只读盘）时自动退回 %LOCALAPPDATA%\EarlyBird；
/// 首次在新位置运行时，把旧目录整体搬过来，老数据不丢（旧目录保留，可随时手动回退）。
/// </summary>
internal static class Paths
{
    public static string ShellDir { get; }

    static Paths()
    {
        ShellDir = Resolve();
    }

    private static string Resolve()
    {
        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EarlyBird");

        try
        {
            var portable = Path.Combine(AppContext.BaseDirectory, "UserData");
            Directory.CreateDirectory(portable);

            // 可写探针：目录已存在时 CreateDirectory 不抛异常，真正落一个文件才算可写
            var probe = Path.Combine(portable, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);

            TryMigrate(fallback, portable);
            return portable;
        }
        catch
        {
            // 发行版文件夹只读 / 落盘失败 → 退回用户目录，程序照常可用
            try { Directory.CreateDirectory(fallback); } catch { }
            return fallback;
        }
    }

    /// <summary>旧位置有数据而新位置为空 → 一次性整体搬迁（此时尚未启动 WebView2，无文件锁）。</summary>
    private static void TryMigrate(string oldDir, string newDir)
    {
        try
        {
            if (!Directory.Exists(oldDir)) return;
            if (Directory.EnumerateFileSystemEntries(newDir).Any()) return;   // 新位置已用过 → 不动

            CopyTree(oldDir, newDir);
        }
        catch
        {
            // 迁移失败不拦启动：WebView2 会在新位置建立空档案，最坏情况是看不到旧打卡数据
        }
    }

    private static void CopyTree(string src, string dst)
    {
        foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));

        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            try { File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), overwrite: false); }
            catch { /* 单个文件被占用/无权限 → 跳过，不让整个迁移失败 */ }
        }
    }
}
