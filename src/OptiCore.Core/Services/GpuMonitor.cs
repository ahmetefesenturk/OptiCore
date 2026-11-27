using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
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

public sealed record GameSuggestion(string Name, string ExePath, string Platform = "Steam");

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

    public static bool GetGameCompatOverride(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var val = Tweaks.RegistryHelper.ReadValue(
            RegistryHive.CurrentUser,
            @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
            exePath)?.ToString() ?? "";
        return val.Contains("DISABLEDXMAXIMIZEDWINDOWEDMODE", StringComparison.OrdinalIgnoreCase);
    }

    public static void SetGameCompatOverride(string exePath, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException("Oyun yolu geçersiz.");

        const string regPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
        if (enabled)
        {
            BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, regPath, exePath, "game-compat", $"FSO/DPI: {Path.GetFileName(exePath)}");
            Tweaks.RegistryHelper.WriteValue(RegistryHive.CurrentUser, regPath, exePath, RegistryValueKind.String, "~ DISABLEDXMAXIMIZEDWINDOWEDMODE HIGHDPIAWARE");
            AppLogger.Info($"Oyun bazlı FSO/DPI geçersiz kılma açıldı: {exePath}");
        }
        else
        {
            if (!BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, regPath, exePath))
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var key = hkcu.OpenSubKey(regPath, writable: true);
                key?.DeleteValue(exePath, throwOnMissingValue: false);
            }
            AppLogger.Info($"Oyun bazlı FSO/DPI geçersiz kılma kapatıldı: {exePath}");
        }
    }

    public static void AddGameToMyGames(string exePath)
    {
        SetGpuPreference(exePath, highPerformance: true);
        SettingsStore.Update(s =>
        {
            if (!s.MyGameExes.Contains(exePath, StringComparer.OrdinalIgnoreCase))
                s.MyGameExes.Add(exePath);
        });
        SyncSingleGameQosBestEffort(exePath, add: true);
    }

    public static void RemoveGameFromMyGames(string exePath)
    {
        BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", exePath);
        BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", exePath);
        SettingsStore.Update(s => s.MyGameExes.RemoveAll(x => string.Equals(x, exePath, StringComparison.OrdinalIgnoreCase)));
        SyncSingleGameQosBestEffort(exePath, add: false);
    }

    private static void SyncSingleGameQosBestEffort(string exePath, bool add)
    {
        try
        {
            var qosTweak = Tweaks.TweakCatalog.All.FirstOrDefault(t => t.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase));
            if (qosTweak?.GetState() != Models.TweakState.Applied)
                return;

            var exeName = Path.GetFileName(exePath);
            var policyName = $"OptiCore_QoS_{Path.GetFileNameWithoutExtension(exePath)}";
            var escapedExe = exeName.Replace("'", "''");
            var escapedPol = policyName.Replace("'", "''");

            if (add)
            {
                ProcessRunner.RunPowerShellSync(
                    $"Remove-NetQosPolicy -Name '{escapedPol}' -Confirm:$false -ErrorAction SilentlyContinue; " +
                    $"New-NetQosPolicy -Name '{escapedPol}' -AppPathNameMatchCondition '{escapedExe}' -DSCPAction 46 -NetworkProfile All -ErrorAction SilentlyContinue | Out-Null",
                    6000);
            }
            else
            {
                ProcessRunner.RunPowerShellSync(
                    $"Remove-NetQosPolicy -Name '{escapedPol}' -Confirm:$false -ErrorAction SilentlyContinue",
                    6000);
            }
        }
        catch { }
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
                            suggestions.Add(new GameSuggestion(Path.GetFileName(gameDir), exe, "Steam"));
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return suggestions.DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
    }

    public static List<GameSuggestion> DetectEpicGames()
    {
        var manifestsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        return ParseEpicManifestDirectory(manifestsDir);
    }

    internal static List<GameSuggestion> ParseEpicManifestDirectory(string manifestDir)
    {
        var suggestions = new List<GameSuggestion>();
        if (string.IsNullOrWhiteSpace(manifestDir) || !Directory.Exists(manifestDir))
            return suggestions;

        try
        {
            foreach (var itemFile in Directory.EnumerateFiles(manifestDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(itemFile));
                    var root = doc.RootElement;

                    if (root.TryGetProperty("bIsIncompleteInstall", out var incProp)
                        && incProp.ValueKind == JsonValueKind.True)
                        continue;

                    var displayName = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                    var installLocation = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() : null;
                    var launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;

                    if (string.IsNullOrWhiteSpace(installLocation) || string.IsNullOrWhiteSpace(launchExe))
                        continue;

                    if (root.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                    {
                        bool isEngine = cats.EnumerateArray().Any(c =>
                            c.GetString()?.Contains("engines", StringComparison.OrdinalIgnoreCase) == true);
                        if (isEngine) continue;
                    }

                    var fullExe = Path.GetFullPath(Path.Combine(installLocation, launchExe.Replace('/', Path.DirectorySeparatorChar)));
                    if (!File.Exists(fullExe) || IsIgnoredGameExe(fullExe))
                        continue;

                    var name = string.IsNullOrWhiteSpace(displayName)
                        ? Path.GetFileNameWithoutExtension(fullExe)
                        : displayName.Trim();
                    suggestions.Add(new GameSuggestion(name, fullExe, "Epic Games"));
                }
                catch { }
            }
        }
        catch { }

        return suggestions.DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
    }

    public static List<GameSuggestion> DetectRiotGames()
    {
        var jsonPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "RiotClientInstalls.json");
        if (!File.Exists(jsonPath))
            return new List<GameSuggestion>();

        try
        {
            return ParseRiotInstallsJson(File.ReadAllText(jsonPath));
        }
        catch
        {
            return new List<GameSuggestion>();
        }
    }

    internal static List<GameSuggestion> ParseRiotInstallsJson(string json)
    {
        var suggestions = new List<GameSuggestion>();
        if (string.IsNullOrWhiteSpace(json))
            return suggestions;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("associated_client", out var assoc) || assoc.ValueKind != JsonValueKind.Object)
                return suggestions;

            foreach (var prop in assoc.EnumerateObject())
            {
                var installDir = prop.Name.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
                if (!Directory.Exists(installDir))
                    continue;

                var candidate = ResolveRiotGameExecutable(installDir);
                if (candidate != null)
                    suggestions.Add(new GameSuggestion(candidate.Value.Name, candidate.Value.ExePath, "Riot Games"));
            }
        }
        catch { }

        return suggestions.DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private static (string Name, string ExePath)? ResolveRiotGameExecutable(string installDir)
    {
        var lolExe = Path.Combine(installDir, "Game", "League of Legends.exe");
        if (File.Exists(lolExe))
            return ("League of Legends", lolExe);

        var valExe = Path.Combine(installDir, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
        if (File.Exists(valExe))
            return ("VALORANT", valExe);

        var lorExe = Path.Combine(installDir, "LoR.exe");
        if (File.Exists(lorExe))
            return ("Legends of Runeterra", lorExe);

        try
        {
            var fallback = Directory.EnumerateFiles(installDir, "*.exe", SearchOption.AllDirectories)
                .FirstOrDefault(e => !IsIgnoredGameExe(e)
                    && !Path.GetFileName(e).Contains("RiotClient", StringComparison.OrdinalIgnoreCase));
            if (fallback != null)
            {
                var folderName = Path.GetFileName(installDir);
                var name = folderName.Equals("live", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileName(Path.GetDirectoryName(installDir) ?? installDir)
                    : folderName;
                return (name, fallback);
            }
        }
        catch { }

        return null;
    }

    public static List<GameSuggestion> DetectXboxGames()
    {
        var suggestions = new List<GameSuggestion>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                        continue;

                    var xboxRoot = Path.Combine(drive.Name, "XboxGames");
                    if (!Directory.Exists(xboxRoot))
                        continue;

                    foreach (var gameDir in Directory.EnumerateDirectories(xboxRoot))
                    {
                        var folderName = Path.GetFileName(gameDir);
                        if (folderName.Equals("GameSave", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var contentDir = Path.Combine(gameDir, "Content");
                        var searchDir = Directory.Exists(contentDir) ? contentDir : gameDir;

                        var foundExe = TryReadXboxGameConfigExe(searchDir);
                        if (foundExe == null)
                        {
                            foundExe = Directory.EnumerateFiles(searchDir, "*.exe", SearchOption.TopDirectoryOnly)
                                .FirstOrDefault(e => !IsIgnoredGameExe(e)
                                    && !Path.GetFileNameWithoutExtension(e).Equals("gamelaunchhelper", StringComparison.OrdinalIgnoreCase));
                        }

                        if (!string.IsNullOrEmpty(foundExe) && File.Exists(foundExe))
                            suggestions.Add(new GameSuggestion(folderName, foundExe, "Xbox / GamePass"));
                    }
                }
                catch { }
            }
        }
        catch { }

        return suggestions.DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase).Take(40).ToList();
    }

    private static string? TryReadXboxGameConfigExe(string contentDir)
    {
        try
        {
            var cfg = Path.Combine(contentDir, "MicrosoftGame.config");
            if (!File.Exists(cfg)) return null;
            var xdoc = XDocument.Load(cfg);
            var exeName = xdoc.Descendants("Executable")
                .Select(el => el.Attribute("Name")?.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (string.IsNullOrWhiteSpace(exeName)) return null;
            var candidate = Path.Combine(contentDir, exeName);
            return File.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    public static List<GameSuggestion> DetectAllInstalledGames()
    {
        var all = new List<GameSuggestion>();
        all.AddRange(DetectSteamGames());
        all.AddRange(DetectEpicGames());
        all.AddRange(DetectRiotGames());
        all.AddRange(DetectXboxGames());

        return all
            .DistinctBy(s => s.ExePath, StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s.Platform, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
    }

    private static bool IsIgnoredGameExe(string exePath)
    {
        var f = Path.GetFileNameWithoutExtension(exePath);
        return f.Contains("unins", StringComparison.OrdinalIgnoreCase)
            || f.Contains("crash", StringComparison.OrdinalIgnoreCase)
            || f.Contains("redist", StringComparison.OrdinalIgnoreCase)
            || f.Contains("setup", StringComparison.OrdinalIgnoreCase)
            || f.Equals("UnityCrashHandler64", StringComparison.OrdinalIgnoreCase)
            || f.Equals("UnityCrashHandler32", StringComparison.OrdinalIgnoreCase);
    }
}
