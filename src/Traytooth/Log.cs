namespace Traytooth;

/// <summary>Tiny append-only log at %LOCALAPPDATA%\Traytooth\log.txt (trimmed at 512 KB).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static string FilePath { get; } = Path.Combine(FastPairCatalog.DataDir, "log.txt");

    public static void Info(string text) => Write("INFO ", text);
    public static void Error(string where, Exception ex) => Write("ERROR", $"{where}: {ex}");

    private static void Write(string level, string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(FastPairCatalog.DataDir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {text}{Environment.NewLine}");
            }
            catch { }
        }
    }

    /// <summary>Runs a callback and logs instead of crashing (callbacks from native code must never throw).</summary>
    public static void Guard(string where, Action action)
    {
        try { action(); }
        catch (Exception ex) { Error(where, ex); }
    }
}
