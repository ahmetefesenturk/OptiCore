using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed class CleanCategoryItem
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public bool IsSelected { get; set; } = true;

    public string SizeDisplay => FormatBytes(SizeBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }
}

public sealed record CleanRunResult(long DeletedBytes, int DeletedFiles, int SkippedFiles);

public static class DiskCleaner
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    public static List<CleanCategoryItem> GetDefinitions()
    {
        return new List<CleanCategoryItem>
        {
            new() { Id = "user-temp", Title = "Kullanıcı Geçici Dosyaları", Description = "%TEMP% klasöründeki geçici dosyalar.", IsSelected = true },
            new() { Id = "win-temp", Title = "Windows Geçici Dosyaları", Description = "C:\\Windows\\Temp altındaki sistem geçici dosyaları.", IsSelected = true },
            new() { Id = "wu-cache", Title = "Windows Update İndirme Önbelleği", Description = "SoftwareDistribution\\Download içindeki eski güncelleme dosyaları.", IsSelected = true },
            new() { Id = "dx-cache", Title = "DirectX Gölgelendirici Önbelleği (Shader Cache)", Description = "DİKKAT: Temizlenirse oyunlar ilk açılışta shader derleyebilir (yalnızca grafik hatasında önerilir).", IsSelected = false },
            new() { Id = "nv-cache", Title = "NVIDIA Gölgelendirici Önbelleği (Shader Cache)", Description = "DİKKAT: Temizlenirse oyunlar ilk açılışta shader derleyebilir (yalnızca grafik hatasında önerilir).", IsSelected = false },
            new() { Id = "amd-cache", Title = "AMD Gölgelendirici Önbelleği (Shader Cache)", Description = "DİKKAT: Temizlenirse oyunlar ilk açılışta shader derleyebilir (yalnızca grafik hatasında önerilir).", IsSelected = false },
            new() { Id = "crash-dumps", Title = "Çökme Dökümleri (Crash Dumps)", Description = "Uygulama ve sistem minidump hata dökümleri.", IsSelected = true },
            new() { Id = "thumb-cache", Title = "Küçük Resim Önbelleği", Description = "Windows Explorer thumbcache_*.db dosyaları.", IsSelected = true },
            new() { Id = "recycle-bin", Title = "Geri Dönüşüm Kutusu", Description = "Silinmiş dosyaları kalıcı olarak boşaltır.", IsSelected = false },
            new() { Id = "do-cache", Title = "Teslim İyileştirme Önbelleği", Description = "Windows Delivery Optimization indirme önbelleği.", IsSelected = true },
            new() { Id = "wer-reports", Title = "Windows Hata Raporları (WER)", Description = "Eski Windows hata rapor kuyruğu ve çekirdek dökümleri.", IsSelected = true },
            new() { Id = "discord-cache", Title = "Discord Önbelleği", Description = "Discord Cache, Code Cache ve GPUCache dosyaları (oturumunuz silinmez).", IsSelected = true },
            new() { Id = "steam-cache", Title = "Steam Web Önbelleği (htmlcache)", Description = "Steam mağaza/tarayıcı önbelleğini temizler; oyunlarınıza ve oturumunuza dokunmaz.", IsSelected = true },
            new() { Id = "epic-cache", Title = "Epic Games Web Önbelleği", Description = "Epic Games Launcher webcache klasörünü temizler; kurulu oyunlar silinmez.", IsSelected = true },
            new() { Id = "spotify-cache", Title = "Spotify Önbelleği", Description = "Spotify geçici medya/tarayıcı önbelleğini temizler.", IsSelected = false },
            new() { Id = "browser-cache", Title = "Tarayıcı Önbelleği (Chrome/Edge/Brave/Opera)", Description = "Yalnızca önbellek dosyalarını temizler; şifre, geçmiş ve çerezlere dokunmaz.", IsSelected = false },
            new() { Id = "dev-caches", Title = "Geliştirici Önbellekleri (NuGet/npm/Unity/Unreal)", Description = "DİKKAT: Unity/Unreal DDC silinirse projeler açılışta varlık ve shaderları yeniden derler.", IsSelected = false }
        };
    }

    public static Task<List<CleanCategoryItem>> ScanAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var items = GetDefinitions();
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                ScanCategory(item);
            }
            return items;
        }, ct);
    }

    public static Task<long> MeasureBasicTempBytesAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            long total = 0;
            foreach (var id in new[] { "user-temp", "win-temp" })
            {
                ct.ThrowIfCancellationRequested();
                foreach (var dir in GetCategoryDirectories(id))
                {
                    var (b, _) = MeasureDirectory(dir);
                    total += b;
                }
            }
            return total;
        }, ct);
    }

    private static void ScanCategory(CleanCategoryItem item)
    {
        long bytes = 0;
        int files = 0;

        switch (item.Id)
        {
            case "recycle-bin":
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                if (SHQueryRecycleBin(null, ref info) == 0)
                {
                    bytes = info.i64Size;
                    files = (int)Math.Min(int.MaxValue, info.i64NumItems);
                }
                break;

            case "thumb-cache":
                var explorerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
                if (Directory.Exists(explorerDir))
                {
                    foreach (var f in SafeEnumerateFiles(explorerDir, "thumbcache_*.db", SearchOption.TopDirectoryOnly))
                    {
                        bytes += SafeFileLength(f);
                        files++;
                    }
                }
                break;

            case "do-cache":
                var doDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"SoftwareDistribution\DeliveryOptimization");
                (bytes, files) = MeasureDirectory(doDir);
                break;

            default:
                foreach (var dir in GetCategoryDirectories(item.Id))
                {
                    var (b, c) = MeasureDirectory(dir);
                    bytes += b;
                    files += c;
                }
                break;
        }

        item.SizeBytes = bytes;
        item.FileCount = files;
    }

    public static Task<CleanRunResult> CleanAsync(IEnumerable<CleanCategoryItem> selectedCategories, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            long deletedBytes = 0;
            int deletedFiles = 0;
            int skippedFiles = 0;

            foreach (var item in selectedCategories.Where(c => c.IsSelected))
            {
                ct.ThrowIfCancellationRequested();
                switch (item.Id)
                {
                    case "recycle-bin":
                        var before = item.SizeBytes;
                        var beforeCount = item.FileCount;
                        if (SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND) == 0)
                        {
                            deletedBytes += before;
                            deletedFiles += beforeCount;
                        }
                        break;

                    case "wu-cache":
                        Tweaks.ServiceHelper.StopService("wuauserv");
                        Tweaks.ServiceHelper.StopService("BITS");
                        foreach (var dir in GetCategoryDirectories("wu-cache"))
                        {
                            var (db, df, sf) = DeleteDirectoryContents(dir);
                            deletedBytes += db; deletedFiles += df; skippedFiles += sf;
                        }
                        Tweaks.ServiceHelper.StartService("wuauserv");
                        break;

                    case "do-cache":
                        var doRes = ProcessRunner.RunPowerShellSync("Delete-DeliveryOptimizationCache -Force -ErrorAction SilentlyContinue");
                        if (doRes.ExitCode == 0)
                        {
                            deletedBytes += item.SizeBytes;
                            deletedFiles += item.FileCount;
                        }
                        break;

                    case "thumb-cache":
                        var explorerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
                        foreach (var f in SafeEnumerateFiles(explorerDir, "thumbcache_*.db", SearchOption.TopDirectoryOnly))
                        {
                            var len = SafeFileLength(f);
                            try { File.Delete(f); deletedBytes += len; deletedFiles++; }
                            catch { skippedFiles++; }
                        }
                        break;

                    default:
                        foreach (var dir in GetCategoryDirectories(item.Id))
                        {
                            var (db, df, sf) = DeleteDirectoryContents(dir);
                            deletedBytes += db; deletedFiles += df; skippedFiles += sf;
                        }
                        break;
                }
            }

            AppLogger.Info($"Disk temizliği tamamlandı: {CleanCategoryItem.FormatBytes(deletedBytes)} silindi, {deletedFiles} dosya, {skippedFiles} atlandı.");
            return new CleanRunResult(deletedBytes, deletedFiles, skippedFiles);
        }, ct);
    }

    private static IEnumerable<string> GetCategoryDirectories(string id)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return id switch
        {
            "user-temp" => new[] { Path.GetTempPath() },
            "win-temp" => new[] { Path.Combine(win, "Temp") },
            "wu-cache" => new[] { Path.Combine(win, @"SoftwareDistribution\Download") },
            "dx-cache" => new[] { Path.Combine(local, "D3DSCache") },
            "nv-cache" => new[] { Path.Combine(local, @"NVIDIA\DXCache"), Path.Combine(local, @"NVIDIA\GLCache") },
            "amd-cache" => new[] { Path.Combine(local, @"AMD\DxCache") },
            "crash-dumps" => new[] { Path.Combine(local, "CrashDumps"), Path.Combine(win, "Minidump") },
            "wer-reports" => new[]
            {
                Path.Combine(progData, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(win, "LiveKernelReports")
            },
            "discord-cache" => new[]
            {
                Path.Combine(roaming, @"discord\Cache\Cache_Data"),
                Path.Combine(roaming, @"discord\Code Cache"),
                Path.Combine(roaming, @"discord\GPUCache")
            },
            "steam-cache" => new[]
            {
                Path.Combine(local, @"Steam\htmlcache")
            },
            "epic-cache" => GetEpicWebCaches(local),
            "spotify-cache" => new[]
            {
                Path.Combine(local, @"Spotify\Data"),
                Path.Combine(local, @"Spotify\Browser\Cache")
            },
            "browser-cache" => new[]
            {
                Path.Combine(local, @"Google\Chrome\User Data\Default\Cache\Cache_Data"),
                Path.Combine(local, @"Google\Chrome\User Data\Default\Code Cache"),
                Path.Combine(local, @"Microsoft\Edge\User Data\Default\Cache\Cache_Data"),
                Path.Combine(local, @"Microsoft\Edge\User Data\Default\Code Cache"),
                Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data\Default\Cache\Cache_Data"),
                Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data\Default\Code Cache"),
                Path.Combine(local, @"Opera Software\Opera GX Stable\Cache\Cache_Data"),
                Path.Combine(local, @"Opera Software\Opera GX Stable\Code Cache")
            },
            "dev-caches" => new[]
            {
                Path.Combine(local, @"NuGet\v3-cache"),
                Path.Combine(local, "npm-cache"),
                Path.Combine(local, @"Unity\cache"),
                Path.Combine(local, @"UnrealEngine\Common\DerivedDataCache")
            },
            _ => Array.Empty<string>()
        };
    }

    private static string[] GetEpicWebCaches(string localAppData)
    {
        try
        {
            var savedDir = Path.Combine(localAppData, @"EpicGamesLauncher\Saved");
            if (!Directory.Exists(savedDir)) return Array.Empty<string>();
            return Directory.GetDirectories(savedDir, "webcache*");
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static async Task<ProcessResult> RunWinSxSCleanupAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Windows bileşen deposu (WinSxS) eski güncelleme artıkları temizleniyor...");
        var res = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup", progress, ct, timeoutMs: 300000).ConfigureAwait(false);
        progress?.Report(res.ExitCode == 0 ? "WinSxS temizliği tamamlandı." : $"DISM çıkış kodu: {res.ExitCode}");
        return res;
    }

    private static (long Bytes, int Count) MeasureDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        long bytes = 0;
        int count = 0;
        foreach (var file in SafeEnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            bytes += SafeFileLength(file);
            count++;
        }
        return (bytes, count);
    }

    private static bool IsProtectedExtractPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var dotNetTemp = Path.GetFullPath(Path.Combine(Path.GetTempPath(), ".net"));
            if (full.StartsWith(dotNetTemp, StringComparison.OrdinalIgnoreCase))
                return true;

            var baseDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrEmpty(baseDir) && full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch { }
        return false;
    }

    private static (long DeletedBytes, int DeletedFiles, int SkippedFiles) DeleteDirectoryContents(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0, 0);
        long deletedBytes = 0;
        int deletedFiles = 0;
        int skipped = 0;

        foreach (var file in SafeEnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (IsProtectedExtractPath(file))
            {
                skipped++;
                continue;
            }
            var len = SafeFileLength(file);
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                deletedBytes += len;
                deletedFiles++;
            }
            catch
            {
                skipped++;
            }
        }

        foreach (var sub in SafeEnumerateDirectories(dir))
        {
            if (IsProtectedExtractPath(sub)) continue;
            try
            {
                if (!Directory.EnumerateFileSystemEntries(sub).Any())
                    Directory.Delete(sub, false);
            }
            catch { }
        }

        return (deletedBytes, deletedFiles, skipped);
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root, string pattern, SearchOption option)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            string[] files = Array.Empty<string>();
            try { files = Directory.GetFiles(current, pattern); } catch { }
            foreach (var f in files) yield return f;

            if (option == SearchOption.AllDirectories)
            {
                string[] dirs = Array.Empty<string>();
                try { dirs = Directory.GetDirectories(current); } catch { }
                foreach (var d in dirs) stack.Push(d);
            }
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        var result = new List<string>();
        try
        {
            foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                result.Add(d);
            result.Sort((a, b) => b.Length.CompareTo(a.Length));
        }
        catch { }
        return result;
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }
}
