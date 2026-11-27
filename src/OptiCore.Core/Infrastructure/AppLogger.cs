using System;
using System.IO;
using System.Text;

namespace OptiCore.Core.Infrastructure;

public static class AppLogger
{
    public const long DefaultMaxLogBytes = 2L * 1024 * 1024;
    internal static long MaxLogBytes { get; set; } = DefaultMaxLogBytes;

    private static readonly object SyncLock = new();
    public static event Action<string>? LogWritten;

    public static void Info(string message) => Write("BILGI", message);
    public static void Warn(string message) => Write("UYARI", message);
    public static void Error(string message, Exception? ex = null)
    {
        var text = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("HATA", text);
    }

    private static void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
        lock (SyncLock)
        {
            try
            {
                var logPath = AppPaths.LogFile;
                var prevLogPath = AppPaths.PreviousLogFile;
                RotateIfNeededUnsafe(logPath, prevLogPath);
                File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Non-elevated runs might not have ProgramData write access; ignore silently.
            }
        }
        LogWritten?.Invoke(line);
    }

    private static void RotateIfNeededUnsafe(string logPath, string prevLogPath)
    {
        try
        {
            var fi = new FileInfo(logPath);
            if (fi.Exists && fi.Length >= MaxLogBytes)
                File.Move(logPath, prevLogPath, overwrite: true);
        }
        catch
        {
            // Ignore rotation failure so logging continues best-effort.
        }
    }
}
