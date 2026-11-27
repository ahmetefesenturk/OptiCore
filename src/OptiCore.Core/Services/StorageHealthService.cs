using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Services;

public sealed record DiskHealthInfo(
    string Name,
    string MediaType,
    string HealthStatus,
    long SizeBytes,
    int? WearPercent,
    int? TemperatureC,
    long? ReadErrors,
    long? WriteErrors)
{
    public string SizeDisplay => SizeBytes > 0 ? $"{SizeBytes / (1024.0 * 1024 * 1024):F0} GB" : "-";
    public string WearDisplay => WearPercent.HasValue ? $"%{WearPercent.Value}" : "Bilinmiyor";
    public string TempDisplay => TemperatureC.HasValue && TemperatureC.Value > 0 ? $"{TemperatureC.Value} °C" : "-";
}

public static class StorageHealthService
{
    public static List<DiskHealthInfo> GetDiskHealth(SystemProfile? fallbackProfile = null)
    {
        var list = new List<DiskHealthInfo>();
        try
        {
            const string script =
                "Get-PhysicalDisk | ForEach-Object { " +
                "$r = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; " +
                "[PSCustomObject]@{ Name=$_.FriendlyName; MediaType=$_.MediaType.ToString(); Health=$_.HealthStatus.ToString(); Size=$_.Size; Wear=$r.Wear; Temp=$r.Temperature; ReadErr=$r.ReadErrorsTotal; WriteErr=$r.WriteErrorsTotal } " +
                "} | ConvertTo-Json -Compress";

            var res = ProcessRunner.RunPowerShellSync(script, 15000);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                using var doc = JsonDocument.Parse(res.StdOut.Trim());
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                        list.Add(ParseDisk(el));
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    list.Add(ParseDisk(doc.RootElement));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Disk sağlık bilgisi okunamadı: {ex.Message}");
        }

        if (list.Count == 0 && fallbackProfile != null)
        {
            foreach (var d in fallbackProfile.Disks)
                list.Add(new DiskHealthInfo(d.FriendlyName, d.MediaType, "Bilinmiyor", d.SizeBytes, null, null, null, null));
        }

        return list;
    }

    private static DiskHealthInfo ParseDisk(JsonElement el)
    {
        string name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "Disk" : "Disk";
        string media = el.TryGetProperty("MediaType", out var m) ? m.GetString() ?? "-" : "-";
        string health = el.TryGetProperty("Health", out var h) ? h.GetString() ?? "-" : "-";
        long size = el.TryGetProperty("Size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
        int? wear = el.TryGetProperty("Wear", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null;
        int? temp = el.TryGetProperty("Temp", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : null;
        long? rErr = el.TryGetProperty("ReadErr", out var re) && re.ValueKind == JsonValueKind.Number ? re.GetInt64() : null;
        long? wErr = el.TryGetProperty("WriteErr", out var we) && we.ValueKind == JsonValueKind.Number ? we.GetInt64() : null;

        return new DiskHealthInfo(name, media, health, size, wear, temp, rErr, wErr);
    }

    public static async Task<ProcessResult> RunSsdTrimAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("SSD sürücüleri tespit ediliyor...");
        var listRes = ProcessRunner.RunPowerShellSync(
            "Get-PhysicalDisk | Where-Object { $_.MediaType -eq 'SSD' } | Get-Disk | Get-Partition | Where-Object { $_.DriveLetter -match '^[A-Z]$' } | Select-Object -ExpandProperty DriveLetter -Unique",
            10000);

        var letters = listRes.StdOut
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => char.ToUpperInvariant(s[0]))
            .Distinct()
            .ToList();

        if (letters.Count == 0)
            letters.Add('C');

        ProcessResult lastRes = new(0, "", "");
        foreach (var letter in letters)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"{letter}: sürücüsü için SSD TRIM (ReTrim) çalıştırılıyor...");
            lastRes = await ProcessRunner.RunPowerShellAsync($"Optimize-Volume -DriveLetter {letter} -ReTrim -Verbose", progress, ct, timeoutMs: 120000).ConfigureAwait(false);
        }

        progress?.Report(lastRes.ExitCode == 0 ? $"SSD TRIM tamamlandı ({string.Join(", ", letters.Select(l => $"{l}:"))})." : $"SSD TRIM çıkış kodu: {lastRes.ExitCode}");
        return lastRes;
    }
}
