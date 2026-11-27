using System;
using System.IO;
using System.Text;

namespace OptiCore.Core.Infrastructure;

public static class AppLogger
{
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
                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Non-elevated runs might not have ProgramData write access; ignore silently.
            }
        }
        LogWritten?.Invoke(line);
    }
}
