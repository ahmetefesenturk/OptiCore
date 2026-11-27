using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed record OneClickProgress(
    int Percent,
    int CurrentStep,
    int TotalSteps,
    string SectionTitle,
    string ActionTitle,
    string BenefitText,
    int AppliedSoFar,
    int AlreadyOkSoFar);

public sealed record OneClickSummary(
    bool RestorePointCreated,
    string RestorePointMessage,
    int AppliedTweaksCount,
    int AlreadyOkCount,
    List<string> AppliedTitles,
    List<string> RebootRequiredTitles,
    MemoryCleanResult MemoryResult,
    CleanRunResult TempCleanResult,
    List<string> Warnings,
    bool Cancelled);

public sealed record OneClickPreview(
    List<ITweak> PendingTweaks,
    int AlreadyAppliedCount,
    List<string> ExtraActions);

public static class OneClickOptimizer
{
    public static OneClickPreview Preview(SystemProfile profile)
    {
        var hasGames = SettingsStore.Load().MyGameExes.Count > 0;
        var targets = TweakCatalog.All
            .Where(t => t.Applicable(profile)
                && (t.Risk == TweakRisk.Guvenli || t.Risk == TweakRisk.Orta)
                && t.Id is not "pc-bg-apps"
                    and not "net-rsc-off"
                    and not "net-wifi-roam-power"
                    and not "net-wifi-pref-5ghz"
                    and not "net-wifi-bgscan-off"
                && (hasGames || !t.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var pending = new List<ITweak>();
        int alreadyOk = 0;

        foreach (var tweak in targets)
        {
            try
            {
                if (tweak.GetState() != TweakState.Applied)
                    pending.Add(tweak);
                else
                    alreadyOk++;
            }
            catch
            {
                pending.Add(tweak);
            }
        }

        var extra = new List<string>
        {
            "Sistem Geri Yükleme Noktası oluştur",
            "Arka plan Windows indirmelerini duraklat",
            "DNS önbelleğini temizle",
            "Standby RAM belleğini serbest bırak",
            "Güvenli geçici dosyaları temizle (Shader önbellekleri korunur)"
        };

        return new OneClickPreview(pending, alreadyOk, extra);
    }

    private static string GetCategoryDisplayName(TweakCategory cat) => cat switch
    {
        TweakCategory.Pc => "PC & Performans",
        TweakCategory.Privacy => "Gizlilik & Telemetri",
        TweakCategory.Network => "Ağ & Ping",
        TweakCategory.Gpu => "Ekran Kartı",
        TweakCategory.Dev => "Oyun Geliştirici",
        _ => "Sistem"
    };

    public static Task<OneClickSummary> RunAsync(
        SystemProfile profile,
        IProgress<OneClickProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(async () =>
        {
            var warnings = new List<string>();
            var appliedTitles = new List<string>();
            var rebootTitles = new List<string>();
            int alreadyOk = 0;

            var hasGames = SettingsStore.Load().MyGameExes.Count > 0;
            var targets = TweakCatalog.All
                .Where(t => t.Applicable(profile)
                    && (t.Risk == TweakRisk.Guvenli || t.Risk == TweakRisk.Orta)
                    && t.Id is not "pc-bg-apps"
                        and not "net-rsc-off"
                        and not "net-wifi-roam-power"
                        and not "net-wifi-pref-5ghz"
                        and not "net-wifi-bgscan-off"
                    && (hasGames || !t.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // 1 restore point + N tweaks + 4 cleanup/network steps
            int totalSteps = 1 + targets.Count + 4;
            int step = 0;

            void Report(string section, string action, string benefit)
            {
                int pct = Math.Min(99, Math.Max(1, (int)Math.Round(step * 100.0 / totalSteps)));
                progress?.Report(new OneClickProgress(
                    pct, step, totalSteps, section, action, benefit, appliedTitles.Count, alreadyOk));
            }

            // Step 1: Restore point
            step = 1;
            Report(
                "Güvenlik",
                "Sistem geri yükleme noktası oluşturuluyor",
                "Herhangi bir sorunda tek tıkla önceki duruma dönebilmeniz için güvenli yedek alır.");
            var rpOk = RestorePointService.EnsureSessionRestorePoint(out var rpMsg);
            if (!rpOk) warnings.Add(rpMsg);

            // Steps 2..N+1: Tweaks
            foreach (var tweak in targets)
            {
                if (ct.IsCancellationRequested)
                {
                    return new OneClickSummary(rpOk, rpMsg, appliedTitles.Count, alreadyOk, appliedTitles, rebootTitles,
                        new MemoryCleanResult(MemoryCleaner.GetMemoryStatus(), MemoryCleaner.GetMemoryStatus(), 0, 0, false),
                        new CleanRunResult(0, 0, 0), warnings, Cancelled: true);
                }

                step++;
                Report(GetCategoryDisplayName(tweak.Category), tweak.Title, tweak.Description);

                try
                {
                    if (tweak.GetState() != TweakState.Applied)
                    {
                        tweak.Apply();
                        appliedTitles.Add(tweak.Title);
                        if (tweak.RequiresReboot)
                            rebootTitles.Add(tweak.Title);
                    }
                    else
                    {
                        alreadyOk++;
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"{tweak.Title}: {ex.Message}");
                    AppLogger.Warn($"Tek tıkla optimizasyon uyarısı ({tweak.Id}): {ex.Message}");
                }
            }

            // Step N+2: Background downloads
            step++;
            Report(
                "Ağ & Ping",
                "Arka plan Windows indirmeleri duraklatılıyor",
                "Oyun sırasında ani ping sıçramasına yol açan arka plan güncelleme ve teslim indirmelerini durdurur.");
            if (!ct.IsCancellationRequested)
            {
                try { NetworkMonitor.PauseBackgroundDownloads(); }
                catch (Exception ex) { warnings.Add($"Arka plan indirmeleri durdurulamadı: {ex.Message}"); }
            }

            // Step N+3: Flush DNS
            step++;
            Report(
                "Ağ & Ping",
                "DNS önbelleği temizleniyor",
                "Eski veya yavaş alan adı kayıtlarını temizleyerek bağlantı yanıtını tazeler.");
            if (!ct.IsCancellationRequested)
            {
                ProcessRunner.RunSync("ipconfig", "/flushdns", 8000);
            }

            // Step N+4: Standby RAM clean
            step++;
            Report(
                "Bellek (RAM)",
                "Standby RAM temizleniyor",
                "Oyunlara ve anti-cheat işlemlerine dokunmadan önbellekteki boş belleği serbest bırakır.");
            var memRes = ct.IsCancellationRequested
                ? new MemoryCleanResult(MemoryCleaner.GetMemoryStatus(), MemoryCleaner.GetMemoryStatus(), 0, 0, false)
                : MemoryCleaner.Clean(standbyOnly: true);

            // Step N+5: Safe temp files (shader caches excluded)
            step++;
            Report(
                "Geçici Dosyalar",
                "Güvenli geçici dosyalar temizleniyor",
                "Shader önbelleklerine dokunmadan yalnızca temp, hata raporu ve döküm dosyalarını siler.");
            CleanRunResult cleanRes;
            if (ct.IsCancellationRequested)
            {
                cleanRes = new CleanRunResult(0, 0, 0);
            }
            else
            {
                var scan = await DiskCleaner.ScanAsync(ct).ConfigureAwait(false);
                foreach (var c in scan)
                    c.IsSelected = c.Id is "user-temp" or "win-temp" or "crash-dumps" or "wer-reports" or "thumb-cache";
                cleanRes = await DiskCleaner.CleanAsync(scan, ct).ConfigureAwait(false);
            }

            progress?.Report(new OneClickProgress(
                100,
                totalSteps,
                totalSteps,
                "Tamamlandı",
                "Tüm optimizasyonlar başarıyla tamamlandı",
                "Sisteminiz oyun, geliştirme ve düşük gecikme için optimize edildi.",
                appliedTitles.Count,
                alreadyOk));

            return new OneClickSummary(
                rpOk,
                rpMsg,
                appliedTitles.Count,
                alreadyOk,
                appliedTitles,
                rebootTitles,
                memRes,
                cleanRes,
                warnings,
                Cancelled: false);
        }, ct);
    }
}
