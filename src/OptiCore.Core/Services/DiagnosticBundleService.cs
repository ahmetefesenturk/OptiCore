using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Services;

public static class DiagnosticBundleService
{
    public static List<string> ReadRecentLogLines(int maxLines = 150, bool warningsAndErrorsOnly = false)
    {
        try
        {
            if (!File.Exists(AppPaths.LogFile))
                return new List<string>();

            var lines = File.ReadLines(AppPaths.LogFile)
                .Where(l => !warningsAndErrorsOnly
                    || l.Contains("[WARN]", StringComparison.OrdinalIgnoreCase)
                    || l.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (lines.Count > maxLines)
                lines = lines.Skip(lines.Count - maxLines).ToList();

            return lines;
        }
        catch (Exception ex)
        {
            return new List<string> { $"Log okunamadı: {ex.Message}" };
        }
    }

    public static string ExportDiagnosticZip(string destZipPath, SystemProfile profile)
    {
        var dir = Path.GetDirectoryName(destZipPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(destZipPath))
            File.Delete(destZipPath);

        var opts = new JsonSerializerOptions { WriteIndented = true };

        using var fs = new FileStream(destZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteJsonEntry(zip, "system-profile.json", profile, opts);
        WriteJsonEntry(zip, "system-health.json", SystemHealthService.Collect(), opts);
        WriteJsonEntry(zip, "backups-summary.json", BackupStore.GetAllBackups(), opts);

        if (File.Exists(AppPaths.LogFile))
            zip.CreateEntryFromFile(AppPaths.LogFile, "log.txt");

        if (File.Exists(AppPaths.PreviousLogFile))
            zip.CreateEntryFromFile(AppPaths.PreviousLogFile, "log.prev.txt");

        AppLogger.Info($"Tanılama paketi dışa aktarıldı: {destZipPath}");
        return destZipPath;
    }

    private static void WriteJsonEntry(ZipArchive zip, string entryName, object value, JsonSerializerOptions opts)
    {
        var entry = zip.CreateEntry(entryName);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream);
        writer.Write(JsonSerializer.Serialize(value, opts));
    }
}
