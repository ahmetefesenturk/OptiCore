using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record GpuProcessUsage(
    int Pid,
    string ProcessName,
    string ExePath,
    double GpuPercent,
    double DedicatedVramMb,
    bool IsFlaggedBackground,
    bool IsProtected,
    string GpuPreferenceText);

public sealed record GpuSampleResult(
    bool Supported,
    double TotalGpuPercent,
    List<GpuProcessUsage> Processes);

public sealed record GameSuggestion(string Name, string ExePath);

public static class GpuMonitor
{
    private static readonly Regex PidRegex = new(@"pid_(\d+)_", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> FlaggedGpuBackground = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave",
        "Discord", "Teams", "ms-teams", "Spotify",
        "wallpaper32", "wallpaper64", "msedgewebview2", "Widgets", "WidgetService",
        "SearchHost", "TextInputHost", "Overwolf", "OverwolfBrowser", "GeForceExperience"
    };

    public static Task<GpuSampleResult> SampleAsync(CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("GPU Engine"))
                    return new GpuSampleResult(false, 0, new List<GpuProcessUsage>());

                var engineCat = new PerformanceCounterCategory("GPU Engine");
                var instanceNames = engineCat.GetInstanceNames();
                var counters = new List<(int Pid, PerformanceCounter Counter)>();

                foreach (var inst in instanceNames)
                {
                    var m = PidRegex.Match(inst);
                    if (!m.Success || !int.TryParse(m.Groups[1].Value, out var pid) || pid <= 4)
                        continue;
                    try
                    {
                        var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                        pc.NextValue(); // prime
                        counters.Add((pid, pc));
                    }
                    catch { }
                }

                await Task.Delay(750, ct).ConfigureAwait(false);

                var pidGpu = new Dictionary<int, double>();
                foreach (var (pid, pc) in counters)
                {
                    try
                    {
                        var val = pc.NextValue();
                        if (val > 0.01f)
                            pidGpu[pid] = pidGpu.GetValueOrDefault(pid) + val;
                    }
                    catch { }
                    finally { pc.Dispose(); }
                }

                var vramByPid = ReadDedicatedVramByPid();
                var prefs = ReadDirectXPreferences();

                var allPids = pidGpu.Keys.Union(vramByPid.Keys).Distinct();
                var list = new List<GpuProcessUsage>();
                double totalGpu = 0;

                foreach (var pid in allPids)
                {
                    try
                    {
                        using var proc = Process.GetProcessById(pid);
                        var name = proc.ProcessName;
                        var exe = SafeProcessHelper.TryGetExePath(pid);

                        var gpuPct = Math.Min(100.0, Math.Round(pidGpu.GetValueOrDefault(pid), 1));
                        var vramMb = Math.Round(vramByPid.GetValueOrDefault(pid) / (1024.0 * 1024), 1);

                        if (gpuPct < 0.1 && vramMb < 5.0) continue;
                        totalGpu += gpuPct;

                        var isFlagged = FlaggedGpuBackground.Contains(name);
                        var isProtected = NetworkMonitor.IsProtectedProcess(name, pid);
                        var prefLabel = "Varsayılan";
                        if (!string.IsNullOrEmpty(exe) && prefs.TryGetValue(exe, out var prefVal))
                        {
                            if (prefVal.Contains("GpuPreference=1", StringComparison.OrdinalIgnoreCase)) prefLabel = "Güç Tasarrufu";
                            else if (prefVal.Contains("GpuPreference=2", StringComparison.OrdinalIgnoreCase)) prefLabel = "Yüksek Performans";
                        }

                        list.Add(new GpuProcessUsage(pid, name, exe, gpuPct, vramMb, isFlagged, isProtected, prefLabel));
                    }
                    catch { }
                }

                return new GpuSampleResult(
                    true,
                    Math.Min(100.0, Math.Round(totalGpu, 1)),
                    list.OrderByDescending(p => p.GpuPercent).ThenByDescending(p => p.DedicatedVramMb).ToList());
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"GPU kullanım ölçümü başarısız: {ex.Message}");
                return new GpuSampleResult(false, 0, new List<GpuProcessUsage>());
            }
        }, ct);
    }

    private static Dictionary<int, long> ReadDedicatedVramByPid()
    {
        var map = new Dictionary<int, long>();
        try
        {
            if (!PerformanceCounterCategory.Exists("GPU Process Memory"))
                return map;

            var cat = new PerformanceCounterCategory("GPU Process Memory");
            foreach (var inst in cat.GetInstanceNames())
            {
                var m = PidRegex.Match(inst);
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out var pid) || pid <= 4)
                    continue;
                try
                {
                    using var pc = new PerformanceCounter("GPU Process Memory", "Dedicated Usage", inst, true);
                    var bytes = (long)pc.NextValue();
                    map[pid] = map.GetValueOrDefault(pid) + bytes;
                }
                catch { }
            }
        }
        catch { }
        return map;
    }

    private static Dictionary<string, string> ReadDirectXPreferences()
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = hkcu.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (key == null) return dict;
            foreach (var name in key.GetValueNames())
            {
                var val = key.GetValue(name)?.ToString();
                if (!string.IsNullOrEmpty(val)) dict[name] = val;
            }
        }
        catch { }
        return dict;
    }

    public static void SetGpuPreference(string exePath, bool highPerformance)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException("İşlemin dosya yolu alınamadı (erişim engellendi).");

        const string regPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, regPath, exePath, "gpu-pref", $"GPU Tercihi: {Path.GetFileName(exePath)}");
        var value = highPerformance ? "GpuPreference=2;" : "GpuPreference=1;";
        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = hkcu.CreateSubKey(regPath, writable: true);
        key?.SetValue(exePath, value, RegistryValueKind.String);
        AppLogger.Info($"GPU tercihi ayarlandı: {exePath} -> {value}");
    }

    public static void AddGameToMyGames(string exePath)
    {
        SetGpuPreference(exePath, highPerformance: true);
        SettingsStore.Update(s =>
        {
            if (!s.MyGameExes.Contains(exePath, StringComparer.OrdinalIgnoreCase))
                s.MyGameExes.Add(exePath);
        });
    }

    public static void RemoveGameFromMyGames(string exePath)
    {
        BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", exePath);
        SettingsStore.Update(s => s.MyGameExes.RemoveAll(x => string.Equals(x, exePath, StringComparison.OrdinalIgnoreCase)));
    }

    public static List<GameSuggestion> DetectSteamGames()
    {
        var suggestions = new List<GameSuggestion>();
        try
        {
            var steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)?.ToString()
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");

            if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath))
                return suggestions;

            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var content = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    var lib = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(lib)) libraries.Add(lib);
                }
            }

            foreach (var lib in libraries)
            {
                var commonDir = Path.Combine(lib, "steamapps", "common");
                if (!Directory.Exists(commonDir)) continue;

                foreach (var gameDir in Directory.EnumerateDirectories(commonDir))
                {
                    try
                    {
                        var exes = Directory.EnumerateFiles(gameDir, "*.exe", SearchOption.TopDirectoryOnly)
                            .Where(e =>
                            {
                                var f = Path.GetFileNameWithoutExtension(e);
                                return !f.Contains("unins", StringComparison.OrdinalIgnoreCase)
                                    && !f.Contains("crash", StringComparison.OrdinalIgnoreCase)
                                    && !f.Contains("redist", StringComparison.OrdinalIgnoreCase)
                                    && !f.Equals("UnityCrashHandler64", StringComparison.OrdinalIgnoreCase)
                                    && !f.Equals("UnityCrashHandler32", StringComparison.OrdinalIgnoreCase);
                            })
                            .Take(2);

                        foreach (var exe in exes)
                        {
                            suggestions.Add(new GameSuggestion(Path.GetFileName(gameDir), exe));
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return suggestions.DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
    }
}
