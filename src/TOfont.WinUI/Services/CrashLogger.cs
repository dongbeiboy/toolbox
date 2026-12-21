using System.Diagnostics;
using System.Text;

namespace TOfont.WinUI.Services;

/// <summary>
/// 崩溃日志 — 写到 %LocalAppData%\TOfont\logs\crash.log（失败回退 %TEMP%\TOfont-crash.log），
/// 超过 1 MiB 时轮转为 crash.log.old。写入失败时至少输出到 Debug 而不是静默吞掉。
/// </summary>
public static class CrashLogger
{
    private const long MaxLogBytes = 1_048_576;
    private static readonly object Sync = new();
    private static readonly string FallbackPath =
        Path.Combine(Path.GetTempPath(), "TOfont-crash.log");
    private static readonly string PrimaryPath = ResolvePrimaryPath();

    public static string LogPath => PrimaryPath;

    private static string ResolvePrimaryPath()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TOfont", "logs");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "crash.log");
        }
        catch
        {
            return FallbackPath;
        }
    }

    /// <summary>同步、低分配地记录一条未处理异常。</summary>
    public static void Log(string source, Exception? exception)
    {
        try
        {
            var version = typeof(CrashLogger).Assembly.GetName().Version?.ToString() ?? "unknown";
            var entry = $"[{DateTimeOffset.Now:O}] ({source}) v{version}\n{exception}\n\n";
            lock (Sync)
            {
                if (TryAppend(PrimaryPath, entry))
                    return;
                if (!string.Equals(PrimaryPath, FallbackPath, StringComparison.OrdinalIgnoreCase) &&
                    TryAppend(FallbackPath, entry))
                    return;
                Debug.WriteLine($"[TOfont] 无法写入崩溃日志（{PrimaryPath}）：\n{entry}");
            }
        }
        catch (Exception logError)
        {
            Debug.WriteLine($"[TOfont] 崩溃日志记录失败：{logError.Message}\n({source}) {exception}");
        }
    }

    private static bool TryAppend(string path, string entry)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxLogBytes)
                File.Move(path, path + ".old", overwrite: true);
            File.AppendAllText(path, entry, Encoding.UTF8);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
