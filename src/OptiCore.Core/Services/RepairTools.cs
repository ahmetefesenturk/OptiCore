using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public static class RepairTools
{
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static async Task RunSfcAsync(IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("=== Sistem Dosya Denetleyicisi (sfc /scannow) başlatılıyor ===");
        var res = await ProcessRunner.RunAsync("sfc.exe", "/scannow", log, ct, timeoutMs: 900000, outputEncoding: Encoding.Unicode).ConfigureAwait(false);
        log.Report($"=== sfc /scannow tamamlandı (Çıkış kodu: {res.ExitCode}) ===");
    }

    public static async Task RunDismAsync(IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("=== DISM Görüntü Onarımı (/RestoreHealth) başlatılıyor ===");
        var res = await ProcessRunner.RunAsync("DISM.exe", "/Online /Cleanup-Image /RestoreHealth", log, ct, timeoutMs: 1200000).ConfigureAwait(false);
        log.Report($"=== DISM tamamlandı (Çıkış kodu: {res.ExitCode}) ===");
    }

    public static async Task RunFullRepairAsync(IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("=== Tam Sistem Onarımı Başlatıldı (SFC -> DISM -> SFC) ===");
        await RunSfcAsync(log, ct).ConfigureAwait(false);
        await RunDismAsync(log, ct).ConfigureAwait(false);
        await RunSfcAsync(log, ct).ConfigureAwait(false);
        log.Report("=== Tam Sistem Onarımı Tamamlandı ===");
    }

    public static async Task RunDiskScanAsync(IProgress<string> log, CancellationToken ct = default)
    {
        var drive = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")[0];
        log.Report($"=== Disk Sağlığı Taraması ({drive}: sürücüsü) başlatılıyor ===");

        var psScript = $@"
$vol = Get-Volume -DriveLetter '{drive}' -ErrorAction SilentlyContinue
if ($vol) {{
    Write-Output ""Sürücü: $($vol.DriveLetter): | Dosya Sistemi: $($vol.FileSystem) | Sağlık Durumu: $($vol.HealthStatus) | Çalışma Durumu: $($vol.OperationalStatus)""
}}
$res = Repair-Volume -DriveLetter '{drive}' -Scan -ErrorAction Stop
switch ($res) {{
    'NoErrorsFound'    {{ Write-Output 'Sonuç: Hata bulunmadı (disk dosya sistemi sağlıklı).' }}
    'SpotFixNeeded'    {{ Write-Output 'Sonuç: Küçük dosya sistemi hatası tespit edildi (çevrimiçi düzeltme önerilir).' }}
    'FullRepairNeeded' {{ Write-Output 'Sonuç: Diskte kapsamlı onarım gerekiyor (yeniden başlatma sırasında onarım önerilir).' }}
    default            {{ Write-Output ""Sonuç: $res"" }}
}}";

        bool needsFallback = false;
        try
        {
            var psRes = await ProcessRunner.RunPowerShellAsync(psScript, log, ct, timeoutMs: 600000).ConfigureAwait(false);
            if (psRes.ExitCode != 0)
                needsFallback = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Report($"[UYARI] Repair-Volume çalıştırılamadı: {ex.Message}");
            needsFallback = true;
        }

        if (needsFallback)
        {
            log.Report($"=== Yedek yöntem deneniyor (chkdsk {drive}: /scan) ===");
            try
            {
                var res = await ProcessRunner.RunAsync("chkdsk.exe", $"{drive}: /scan", log, ct, timeoutMs: 600000).ConfigureAwait(false);
                log.Report($"=== chkdsk {drive}: /scan tamamlandı (Çıkış kodu: {res.ExitCode}) ===");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.Report($"[BİLGİ] chkdsk.exe bu sistemde Windows/güvenlik politikası tarafından engellendiği için çalıştırılamadı: {ex.Message}");
            }
        }

        log.Report("=== Disk Sağlığı Taraması tamamlandı ===");
    }

    public static async Task RunNetworkResetAsync(IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("=== Ağ Yığını Sıfırlama başlatılıyor ===");

        async Task RunStepAsync(string exe, string args, int timeoutMs)
        {
            try
            {
                await ProcessRunner.RunAsync(exe, args, log, ct, timeoutMs).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.Report($"[UYARI] '{exe} {args}' atlandı: {ex.Message}");
            }
        }

        await RunStepAsync("ipconfig.exe", "/flushdns", 15000).ConfigureAwait(false);
        await RunStepAsync("netsh.exe", "winsock reset", 20000).ConfigureAwait(false);
        await RunStepAsync("netsh.exe", "int ip reset", 20000).ConfigureAwait(false);
        await RunStepAsync("ipconfig.exe", "/release", 20000).ConfigureAwait(false);
        await RunStepAsync("ipconfig.exe", "/renew", 30000).ConfigureAwait(false);

        SettingsStore.Update(s => s.PendingReboot = true);
        log.Report("=== Ağ sıfırlama tamamlandı. Tam etkili olması için bilgisayarı yeniden başlatın. ===");
    }

    public static Task RunWindowsUpdateResetAsync(IProgress<string> log, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            log.Report("=== Windows Update bileşenleri sıfırlanıyor ===");
            foreach (var svc in new[] { "wuauserv", "BITS", "cryptsvc" })
            {
                ct.ThrowIfCancellationRequested();
                log.Report($"Hizmet durduruluyor: {svc}");
                ServiceHelper.StopService(svc);
            }

            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            TryRenameFolder(Path.Combine(win, "SoftwareDistribution"), Path.Combine(win, $"SoftwareDistribution.old.{stamp}"), log);
            TryRenameFolder(Path.Combine(win, @"System32\catroot2"), Path.Combine(win, $@"System32\catroot2.old.{stamp}"), log);

            foreach (var svc in new[] { "cryptsvc", "BITS", "wuauserv" })
            {
                log.Report($"Hizmet başlatılıyor: {svc}");
                ServiceHelper.StartService(svc);
            }

            log.Report("=== Windows Update sıfırlama tamamlandı ===");
        }, ct);
    }

    public static Task RunIconThumbnailRebuildAsync(IProgress<string> log, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            log.Report("=== Simge ve küçük resim önbelleği yenileniyor ===");
            var explorerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
            int deleted = 0;
            if (Directory.Exists(explorerDir))
            {
                foreach (var pattern in new[] { "iconcache_*.db", "thumbcache_*.db" })
                {
                    foreach (var file in Directory.GetFiles(explorerDir, pattern))
                    {
                        ct.ThrowIfCancellationRequested();
                        try { File.Delete(file); deleted++; }
                        catch (Exception ex) { log.Report($"Atlandı ({Path.GetFileName(file)}): {ex.Message}"); }
                    }
                }
            }
            SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
            try { ProcessRunner.RunSync("ie4uinit.exe", "-show", 10000); } catch { }
            log.Report($"=== Simge önbelleği yenilendi ({deleted} dosya temizlendi) ===");
        }, ct);
    }

    public static async Task RunStoreResetAsync(IProgress<string> log, CancellationToken ct = default)
    {
        log.Report("=== Microsoft Store önbelleği sıfırlanıyor (WSReset.exe) ===");
        var wsResetPath = Path.Combine(Environment.SystemDirectory, "WSReset.exe");
        if (!File.Exists(wsResetPath))
        {
            log.Report("WSReset.exe bu sistemde bulunamadı (Microsoft Store yüklü olmayabilir).");
            return;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = wsResetPath,
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory
            });

            if (proc != null)
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linkedCts.CancelAfter(45000);
                try
                {
                    await proc.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    log.Report("WSReset.exe arka planda çalışmaya devam ediyor (45 sn bekleme süresi doldu).");
                }
            }

            log.Report("=== Microsoft Store sıfırlama komutu tamamlandı ===");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Report($"[BİLGİ] Microsoft Store sıfırlama tamamlanamadı: {ex.Message}");
        }
    }

    private static void TryRenameFolder(string source, string dest, IProgress<string> log)
    {
        try
        {
            if (Directory.Exists(source))
            {
                Directory.Move(source, dest);
                log.Report($"Yeniden adlandırıldı: {source} -> {dest}");
            }
        }
        catch (Exception ex)
        {
            log.Report($"Klasör yeniden adlandırılamadı ({source}): {ex.Message}");
        }
    }
}
