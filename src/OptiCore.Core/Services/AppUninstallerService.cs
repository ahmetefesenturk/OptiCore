using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public enum AppEntryKind
{
    Installed,
    GhostRegistry,
    StoreAppx
}

public sealed record InstalledAppItem(
    string Name,
    string Publisher,
    string Version,
    string InstallLocation,
    string UninstallString,
    string QuietUninstallString,
    string RegistryHive,
    string RegistrySubKey,
    string PackageFullName,
    long EstimatedSizeKb,
    AppEntryKind Kind,
    bool IsProtected,
    string StatusNote)
{
    public string SizeDisplay => EstimatedSizeKb > 0
        ? CleanCategoryItem.FormatBytes(EstimatedSizeKb * 1024L)
        : "-";

    public string KindLabel => Kind switch
    {
        AppEntryKind.GhostRegistry => "Hayalet Kayıt",
        AppEntryKind.StoreAppx => "Store (Appx)",
        _ => "Kurulu"
    };

    public bool CanUninstall => !IsProtected && Kind != AppEntryKind.GhostRegistry
        && (!string.IsNullOrWhiteSpace(UninstallString) || !string.IsNullOrWhiteSpace(QuietUninstallString) || Kind == AppEntryKind.StoreAppx);

    public bool CanCleanGhost => !IsProtected && Kind == AppEntryKind.GhostRegistry;
    public bool CanForceRemove => !IsProtected && Kind != AppEntryKind.StoreAppx && !string.IsNullOrWhiteSpace(RegistrySubKey);
    public bool HasLocation => !string.IsNullOrWhiteSpace(InstallLocation) && Directory.Exists(InstallLocation);
}

public sealed record LeftoverFolderItem(
    string Name,
    string FullPath,
    string LocationLabel,
    long SizeBytes)
{
    public string SizeDisplay => CleanCategoryItem.FormatBytes(SizeBytes);
}

public static class AppUninstallerService
{
    private static readonly string[] ProtectedTokens =
    {
        "Microsoft", "Windows", "NVIDIA", "AMD", "Intel", "Realtek",
        "Vanguard", "Riot Vanguard", "EasyAntiCheat", "BattlEye", "FACEIT", "EA AntiCheat",
        "OptiCore", "Common Files", "WindowsApps", "Package Cache", "Packages",
        "Drivers", "Temp", "Steam", "Epic", "Riot Games", "Valve",
        "Discord", "Google", "Mozilla", "DotNet", "dotnet", "System32", "SysWOW64"
    };

    private static readonly HashSet<string> SystemUninstallExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec.exe", "msiexec", "cmd.exe", "rundll32.exe", "powershell.exe", "wscript.exe"
    };

    public static List<InstalledAppItem> ScanInstalledAndGhostApps()
    {
        var items = new List<InstalledAppItem>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanBranch(RegistryHive hive, RegistryView view, string basePath)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(basePath, writable: false);
                if (root == null) return;

                foreach (var subName in root.GetSubKeyNames())
                {
                    var fullSubPath = $@"{basePath}\{subName}";
                    var uniqueId = $"{hive}:{view}:{fullSubPath}";
                    if (!seenKeys.Add(uniqueId)) continue;

                    try
                    {
                        using var sub = root.OpenSubKey(subName, writable: false);
                        if (sub == null) continue;

                        if (Convert.ToInt32(sub.GetValue("SystemComponent") ?? 0, CultureInfo.InvariantCulture) == 1)
                            continue;
                        if (sub.GetValue("ParentKeyName") != null)
                            continue;

                        var displayName = sub.GetValue("DisplayName")?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(displayName))
                            continue;

                        var publisher = sub.GetValue("Publisher")?.ToString()?.Trim() ?? "";
                        var version = sub.GetValue("DisplayVersion")?.ToString()?.Trim() ?? "";
                        var installLoc = (sub.GetValue("InstallLocation")?.ToString() ?? "").Trim().Trim('"');
                        var uninstall = sub.GetValue("UninstallString")?.ToString()?.Trim() ?? "";
                        var quietUninstall = sub.GetValue("QuietUninstallString")?.ToString()?.Trim() ?? "";

                        long estKb = 0;
                        try
                        {
                            var szObj = sub.GetValue("EstimatedSize");
                            if (szObj != null) estKb = Convert.ToInt64(szObj, CultureInfo.InvariantCulture);
                        }
                        catch { }

                        bool isProtected = IsProtectedApp(displayName, publisher, installLoc);
                        bool isGhost = DetectGhostEntry(installLoc, uninstall, quietUninstall);

                        var statusNote = isProtected
                            ? "Korumalı bileşen"
                            : (isGhost ? "Hayalet kayıt (dosyaları bulunamıyor)" : "Kurulu");

                        items.Add(new InstalledAppItem(
                            displayName,
                            publisher,
                            version,
                            installLoc,
                            uninstall,
                            quietUninstall,
                            hive.ToString(),
                            fullSubPath,
                            "",
                            estKb,
                            isGhost ? AppEntryKind.GhostRegistry : AppEntryKind.Installed,
                            isProtected,
                            statusNote));
                    }
                    catch { }
                }
            }
            catch { }
        }

        const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        ScanBranch(RegistryHive.LocalMachine, RegistryView.Registry64, uninstallPath);
        ScanBranch(RegistryHive.LocalMachine, RegistryView.Registry32, uninstallPath);
        ScanBranch(RegistryHive.CurrentUser, RegistryView.Registry64, uninstallPath);

        return items
            .OrderByDescending(i => i.Kind == AppEntryKind.GhostRegistry)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static async Task<List<InstalledAppItem>> ScanStoreAppsAsync(CancellationToken ct = default)
    {
        var list = new List<InstalledAppItem>();
        const string script =
            "Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable } | " +
            "Select-Object Name, PackageFullName, Publisher, InstallLocation, Version | ConvertTo-Json -Compress";

        var res = await ProcessRunner.RunPowerShellAsync(script, null, ct, timeoutMs: 25000).ConfigureAwait(false);
        if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
            return list;

        try
        {
            using var doc = JsonDocument.Parse(res.StdOut.Trim());
            IEnumerable<JsonElement> elements = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray()
                : new[] { doc.RootElement };

            foreach (var el in elements)
            {
                var name = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
                var fullName = el.TryGetProperty("PackageFullName", out var fn) ? fn.GetString() ?? "" : "";
                var pub = el.TryGetProperty("Publisher", out var p) ? p.GetString() ?? "" : "";
                var loc = el.TryGetProperty("InstallLocation", out var l) ? l.GetString() ?? "" : "";
                var ver = el.TryGetProperty("Version", out var v) ? v.GetString() ?? "" : "";

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(fullName))
                    continue;

                bool isProtected = IsProtectedStorePackage(name);
                list.Add(new InstalledAppItem(
                    name,
                    pub,
                    ver,
                    loc,
                    "",
                    "",
                    "",
                    "",
                    fullName,
                    0,
                    AppEntryKind.StoreAppx,
                    isProtected,
                    isProtected ? "Korumalı sistem/Store paketi" : "Microsoft Store uygulaması"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Store uygulamaları ayrıştırılamadı: {ex.Message}");
        }

        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<(bool Success, string Message)> RunOfficialUninstallerAsync(
        InstalledAppItem item,
        CancellationToken ct = default)
    {
        if (item.IsProtected)
            throw new InvalidOperationException($"Korumalı sistem/sürücü bileşeni kaldırılamaz: {item.Name}");

        if (item.Kind == AppEntryKind.StoreAppx && !string.IsNullOrWhiteSpace(item.PackageFullName))
        {
            var escaped = item.PackageFullName.Replace("'", "''");
            var res = await ProcessRunner.RunPowerShellAsync(
                $"Remove-AppxPackage -Package '{escaped}' -ErrorAction Stop",
                null,
                ct,
                timeoutMs: 60000).ConfigureAwait(false);
            if (res.ExitCode != 0)
                return (false, $"Store paketi kaldırılamadı: {res.StdErr.Trim()}");

            AppLogger.Info($"Store uygulaması kaldırıldı: {item.Name} ({item.PackageFullName})");
            return (true, $"{item.Name} kaldırıldı.");
        }

        var cmd = !string.IsNullOrWhiteSpace(item.UninstallString) ? item.UninstallString : item.QuietUninstallString;
        if (string.IsNullOrWhiteSpace(cmd))
            return (false, "Kaldırma komutu bulunamadı.");

        var (fileName, args) = ParseUninstallCommand(cmd);
        if (string.IsNullOrWhiteSpace(fileName))
            return (false, "Kaldırma komutu çözümlenemedi.");

        if (!fileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
            && !fileName.Equals("msiexec", StringComparison.OrdinalIgnoreCase)
            && Path.IsPathRooted(fileName)
            && !File.Exists(fileName))
        {
            return (false, $"Kaldırıcı dosyası bulunamadı ({fileName}). 'Hayalet Sil' veya 'Zorla Kaldır' kullanabilirsiniz.");
        }

        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            UseShellExecute = true
        });
        if (proc == null)
            return (false, "Kaldırıcı başlatılamadı.");

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        AppLogger.Info($"Kaldırıcı tamamlandı: {item.Name} (Kod={proc.ExitCode})");
        return (proc.ExitCode == 0 || proc.ExitCode == 3010, $"Kaldırma tamamlandı (Çıkış kodu: {proc.ExitCode}).");
    }

    public static void RemoveGhostRegistryEntry(InstalledAppItem item)
    {
        if (item.IsProtected)
            throw new InvalidOperationException($"Korumalı kayıt silinemez: {item.Name}");
        if (string.IsNullOrWhiteSpace(item.RegistrySubKey))
            throw new InvalidOperationException("Kayıt defteri yolu bulunamadı.");
        if (!Enum.TryParse<RegistryHive>(item.RegistryHive, out var hive))
            throw new InvalidOperationException("Geçersiz kayıt defteri kovanı.");

        DeleteSubKeyInBothViews(hive, item.RegistrySubKey);
        AppLogger.Info($"Hayalet uygulama kaydı temizlendi: {item.Name} ({item.RegistryHive}\\{item.RegistrySubKey})");
    }

    public static async Task<string> ForceRemoveStubbornAppAsync(InstalledAppItem item, CancellationToken ct = default)
    {
        if (item.IsProtected)
            throw new InvalidOperationException($"Korumalı uygulama zorla kaldırılamaz: {item.Name}");

        int stoppedCount = 0;
        bool folderMovedToRecycle = false;

        if (!string.IsNullOrWhiteSpace(item.InstallLocation)
            && Directory.Exists(item.InstallLocation)
            && !DiskAnalyzerService.IsProtectedSystemPath(item.InstallLocation)
            && IsSafeFolderTarget(item.InstallLocation))
        {
            var normDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.InstallLocation));
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (SafeProcessHelper.IsProtectedOrAntiCheat(proc.ProcessName, proc.Id))
                        continue;

                    var exe = SafeProcessHelper.TryGetExePath(proc.Id);
                    if (!string.IsNullOrEmpty(exe)
                        && exe.StartsWith(normDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill(entireProcessTree: true);
                        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                        stoppedCount++;
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            try
            {
                DiskAnalyzerService.SendToRecycleBin(normDir);
                folderMovedToRecycle = true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Zorla kaldırmada klasör taşınamadı ({normDir}): {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(item.RegistrySubKey)
            && Enum.TryParse<RegistryHive>(item.RegistryHive, out var hive))
        {
            DeleteSubKeyInBothViews(hive, item.RegistrySubKey);
        }

        AppLogger.Info($"Zorla kaldırma tamamlandı: {item.Name} (Durdurulan süreç={stoppedCount}, Çöpe taşınan klasör={folderMovedToRecycle})");
        return $"{item.Name} temizlendi (Durdurulan süreç: {stoppedCount}, Klasör Geri Dönüşüm Kutusuna: {(folderMovedToRecycle ? "Evet" : "Hayır/Yok")}).";
    }

    public static Task<List<LeftoverFolderItem>> ScanLeftoverFoldersAsync(
        string? filterAppName = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var installed = ScanInstalledAndGhostApps();
            var activeTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in installed.Where(a => a.Kind == AppEntryKind.Installed))
            {
                AddTokens(activeTokens, app.Name);
                AddTokens(activeTokens, app.Publisher);
                if (!string.IsNullOrWhiteSpace(app.InstallLocation))
                    AddTokens(activeTokens, Path.GetFileName(Path.TrimEndingDirectorySeparator(app.InstallLocation)));
            }

            var roots = new (string Label, string Path)[]
            {
                ("Program Files", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                ("Program Files (x86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
                ("ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)),
                ("AppData\\Local", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                ("AppData\\Roaming", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
            };

            var results = new List<LeftoverFolderItem>();
            foreach (var (label, rootPath) in roots)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                    continue;

                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(rootPath))
                    {
                        ct.ThrowIfCancellationRequested();
                        var folderName = Path.GetFileName(dir);
                        if (!IsSafeLeftoverCandidate(folderName, dir, activeTokens))
                            continue;

                        if (!string.IsNullOrWhiteSpace(filterAppName)
                            && !folderName.Contains(filterAppName, StringComparison.OrdinalIgnoreCase)
                            && !filterAppName.Contains(folderName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        long size = MeasureDirectorySizeBounded(dir, maxFiles: 2500, ct);
                        results.Add(new LeftoverFolderItem(folderName, dir, label, size));
                    }
                }
                catch { }
            }

            return results.OrderByDescending(r => r.SizeBytes).Take(120).ToList();
        }, ct);
    }

    public static void RecycleLeftoverFolder(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Directory.Exists(fullPath))
            throw new DirectoryNotFoundException("Klasör bulunamadı.");

        if (DiskAnalyzerService.IsProtectedSystemPath(fullPath) || !IsSafeFolderTarget(fullPath))
            throw new InvalidOperationException($"Korunan sistem/üretici klasörü silinemez: {fullPath}");

        DiskAnalyzerService.SendToRecycleBin(fullPath);
        AppLogger.Info($"Artık uygulama klasörü Geri Dönüşüm Kutusuna taşındı: {fullPath}");
    }

    internal static bool IsSafeLeftoverCandidate(string folderName, string fullPath, IReadOnlySet<string> installedTokens)
    {
        if (string.IsNullOrWhiteSpace(folderName) || folderName.Length < 3)
            return false;

        if (!IsSafeFolderTarget(fullPath))
            return false;

        if (installedTokens.Contains(folderName))
            return false;

        var normalizedFolder = NormalizeToken(folderName);
        if (normalizedFolder.Length >= 4 && installedTokens.Any(t =>
            t.Length >= 4 && (t.Contains(normalizedFolder, StringComparison.OrdinalIgnoreCase)
                || normalizedFolder.Contains(t, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }

        return true;
    }

    private static bool IsSafeFolderTarget(string fullPath)
    {
        if (DiskAnalyzerService.IsProtectedSystemPath(fullPath))
            return false;

        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath));
        foreach (var token in ProtectedTokens)
        {
            if (folderName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    internal static string? ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
                return trimmed[1..endQuote];
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
            return trimmed[..(exeIdx + 4)].Trim('"');

        int spaceIdx = trimmed.IndexOf(' ');
        return spaceIdx > 0 ? trimmed[..spaceIdx] : trimmed;
    }

    private static (string FileName, string Arguments) ParseUninstallCommand(string cmd)
    {
        var trimmed = cmd.Trim();

        // Convert MsiExec /I{GUID} to /X{GUID} for uninstall
        if (trimmed.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var args = trimmed;
            int idx = args.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase);
            int afterExe = args.IndexOf(' ', idx);
            var msiArgs = afterExe > 0 ? args[(afterExe + 1)..].Trim() : "";
            msiArgs = msiArgs.Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase)
                             .Replace("/i{", "/X{", StringComparison.OrdinalIgnoreCase);
            return ("msiexec.exe", msiArgs);
        }

        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
                return (trimmed[1..endQuote], trimmed[(endQuote + 1)..].Trim());
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            int splitAt = exeIdx + 4;
            return (trimmed[..splitAt].Trim('"'), trimmed[splitAt..].Trim());
        }

        int spaceIdx = trimmed.IndexOf(' ');
        return spaceIdx > 0
            ? (trimmed[..spaceIdx], trimmed[(spaceIdx + 1)..].Trim())
            : (trimmed, "");
    }

    private static bool DetectGhostEntry(string installLocation, string uninstallString, string quietUninstall)
    {
        if (!string.IsNullOrWhiteSpace(installLocation) && !Directory.Exists(installLocation))
            return true;

        var cmd = !string.IsNullOrWhiteSpace(uninstallString) ? uninstallString : quietUninstall;
        var exe = ExtractExecutablePath(cmd);
        if (!string.IsNullOrWhiteSpace(exe))
        {
            var exeName = Path.GetFileName(exe);
            if (!SystemUninstallExecutables.Contains(exeName) && Path.IsPathRooted(exe) && !File.Exists(exe))
                return true;
        }

        return false;
    }

    private static bool IsProtectedApp(string name, string publisher, string installLocation)
    {
        var combined = $"{name} {publisher} {installLocation}";
        return ProtectedTokens.Any(t => combined.Contains(t, StringComparison.OrdinalIgnoreCase))
            && (name.Contains("Windows", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Driver", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Vanguard", StringComparison.OrdinalIgnoreCase)
                || name.Contains("AntiCheat", StringComparison.OrdinalIgnoreCase)
                || name.Contains("BattlEye", StringComparison.OrdinalIgnoreCase)
                || name.Contains("OptiCore", StringComparison.OrdinalIgnoreCase)
                || publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                || publisher.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                || publisher.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase)
                || publisher.Contains("Intel", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsProtectedStorePackage(string packageName)
    {
        string[] keep =
        {
            "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller",
            "Microsoft.SecHealthUI", "Microsoft.WindowsTerminal", "Microsoft.VCLibs",
            "Microsoft.NET", "Microsoft.UI.Xaml", "Microsoft.Xbox", "Microsoft.GamingServices",
            "NVIDIA", "AMD", "Intel"
        };
        return keep.Any(k => packageName.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private static void DeleteSubKeyInBothViews(RegistryHive hive, string subKeyPath)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var existing = baseKey.OpenSubKey(subKeyPath, writable: false);
                if (existing != null)
                {
                    baseKey.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
                }
            }
            catch { }
        }
    }

    private static void AddTokens(HashSet<string> set, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        set.Add(raw.Trim());
        var norm = NormalizeToken(raw);
        if (norm.Length >= 3) set.Add(norm);
        foreach (var word in raw.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length >= 3) set.Add(word);
        }
    }

    private static string NormalizeToken(string s)
        => new string(s.Where(char.IsLetterOrDigit).ToArray());

    private static long MeasureDirectorySizeBounded(string dirPath, int maxFiles, CancellationToken ct)
    {
        long total = 0;
        int count = 0;
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            RecurseSubdirectories = true
        };
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", opts))
            {
                ct.ThrowIfCancellationRequested();
                try { total += new FileInfo(file).Length; } catch { }
                if (++count >= maxFiles) break;
            }
        }
        catch { }
        return total;
    }
}
