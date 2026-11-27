using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed record StatusChecklistItem(
    string Key,
    string Title,
    string Detail,
    bool IsOk,
    bool CanFix,
    string FixButtonText = "Düzelt");

public static class StatusService
{
    public static async Task<List<StatusChecklistItem>> EvaluateAsync(
        SystemProfile profile,
        List<NetworkProcessUsage>? netSample = null,
        GpuSampleResult? gpuSample = null,
        List<CleanCategoryItem>? diskScan = null)
    {
        var settings = SettingsStore.Load();
        var tweaksById = TweakCatalog.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        var hasGames = settings.MyGameExes.Count > 0;
        var applicableNet = TweakCatalog.ForCategory(TweakCategory.Network, profile)
            .Where(t => t.Risk != TweakRisk.Gelismis
                && t.Id is not "net-wifi-roam-power" and not "net-wifi-bgscan-off"
                && (hasGames || !t.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var privTweaks = TweakCatalog.ForCategory(TweakCategory.Privacy, profile).ToList();

        // Run all expensive checks concurrently so dashboard loads rapidly
        var startupTask = Task.Run(() => StartupManager.GetStartupEntries().Count(e => e.IsEnabled));
        var tempBytesTask = diskScan != null
            ? Task.FromResult(diskScan.Where(c => c.Id is "user-temp" or "win-temp").Sum(c => c.SizeBytes))
            : DiskCleaner.MeasureBasicTempBytesAsync();
        var powerTask = Task.Run(() => tweaksById["pc-power-plan"].GetState());
        var gameModeTask = Task.Run(() =>
            tweaksById["pc-gamemode"].GetState() == TweakState.Applied
            && tweaksById["pc-gamedvr"].GetState() == TweakState.Applied);
        var netAppliedTask = Task.Run(() => applicableNet.Count(t => t.GetState() == TweakState.Applied));
        var hagsTask = Task.Run(() => tweaksById["pc-hags"].GetState());
        var privDoneTask = Task.Run(() => privTweaks.Count(t => t.GetState() == TweakState.Applied));
        var doSvcTask = Task.Run(() => !ServiceHelper.IsRunning("DoSvc"));

        await Task.WhenAll(startupTask, tempBytesTask, powerTask, gameModeTask, netAppliedTask, hagsTask, privDoneTask, doSvcTask).ConfigureAwait(false);

        var items = new List<StatusChecklistItem>();

        // 1. RAM temizlendi
        var ramFresh = settings.LastRamCleanUtc.HasValue && (DateTime.UtcNow - settings.LastRamCleanUtc.Value).TotalMinutes < 30;
        var ramDetail = ramFresh
            ? $"Son temizlik: {settings.LastRamCleanUtc!.Value.ToLocalTime():HH:mm} ({settings.LastRamFreedMb:F0} MB açıldı)"
            : "Son 30 dakikada RAM temizliği yapılmadı";
        items.Add(new StatusChecklistItem("ram", "RAM temizlendi", ramDetail, ramFresh, !ramFresh, "RAM Temizle"));

        // 2. Gereksiz internet kullananlar durduruldu
        var heavyFlaggedNet = netSample?.Where(n => n.IsFlaggedBackground && n.DownloadKbPerSec + n.UploadKbPerSec > 50).ToList()
            ?? new List<NetworkProcessUsage>();
        var doSvcStopped = doSvcTask.Result;
        var netCleanOk = heavyFlaggedNet.Count == 0 && doSvcStopped;
        var netDetail = netCleanOk
            ? "Arka plan indirme (DoSvc) durduruldu ve yoğun gereksiz trafik yok"
            : (!doSvcStopped ? "Teslim İyileştirme (DoSvc) aktif" : $"{heavyFlaggedNet.Count} arka plan uygulaması internet kullanıyor");
        items.Add(new StatusChecklistItem("bg-net", "Gereksiz internet kullananlar durduruldu", netDetail, netCleanOk, !netCleanOk));

        // 3. Gereksiz GPU kullanımı engellendi
        var heavyFlaggedGpu = gpuSample?.Processes.Where(p => p.IsFlaggedBackground && p.GpuPercent > 2.0).ToList()
            ?? new List<GpuProcessUsage>();
        var gpuCleanOk = heavyFlaggedGpu.Count == 0;
        var gpuDetail = gpuCleanOk
            ? "Arka plan uygulamalarında yüksek GPU kullanımı yok"
            : $"{string.Join(", ", heavyFlaggedGpu.Take(2).Select(x => x.ProcessName))} GPU kullanıyor";
        items.Add(new StatusChecklistItem("bg-gpu", "Gereksiz GPU kullanımı engellendi", gpuDetail, gpuCleanOk, !gpuCleanOk, "GPU Sayfası"));

        // 4. Güç planı
        var powerOk = powerTask.Result == TweakState.Applied;
        items.Add(new StatusChecklistItem(
            "power",
            "Güç planı: Nihai / Yüksek Performans",
            $"Aktif plan: {profile.ActivePowerPlanName}",
            powerOk,
            !powerOk));

        // 5. Oyun Modu / Game DVR
        var gameModeOk = gameModeTask.Result;
        items.Add(new StatusChecklistItem(
            "gamemode",
            "Oyun Modu açık / Game DVR kapalı",
            gameModeOk ? "Oyun Modu etkin, arka plan kaydı kapalı" : "Oyun Modu veya Game DVR optimize edilmemiş",
            gameModeOk,
            !gameModeOk));

        // 6. Ağ optimizasyonu
        var appliedNet = netAppliedTask.Result;
        var netTweaksOk = appliedNet == applicableNet.Count;
        items.Add(new StatusChecklistItem(
            "net-tweaks",
            "Ağ optimizasyonu uygulandı",
            $"{appliedNet}/{applicableNet.Count} ağ ayarı aktif",
            netTweaksOk,
            !netTweaksOk));

        // 7. HAGS
        var hagsOk = hagsTask.Result == TweakState.Applied;
        items.Add(new StatusChecklistItem(
            "hags",
            "GPU Zamanlama (HAGS) açık",
            hagsOk ? "Donanım hızlandırmalı GPU zamanlaması etkin" : "HAGS kapalı (açıldığında yeniden başlatma gerekir)",
            hagsOk,
            !hagsOk));

        // 8. Telemetri
        var privDone = privDoneTask.Result;
        var privOk = privDone == privTweaks.Count;
        items.Add(new StatusChecklistItem(
            "telemetry",
            "Telemetri kapalı",
            $"{privDone}/{privTweaks.Count} gizlilik/telemetri ayarı aktif",
            privOk,
            !privOk));

        // 9. Başlangıç programları
        var startupCount = startupTask.Result;
        items.Add(new StatusChecklistItem(
            "startup",
            $"Başlangıç programları: {startupCount} aktif",
            startupCount <= 6 ? "Başlangıç yükü makul düzeyde" : "Çok sayıda başlangıç programı açık",
            startupCount <= 6,
            startupCount > 6,
            "Yönet"));

        // 10. Geçici dosyalar (shader önbellekleri hariç)
        var tempMb = tempBytesTask.Result / (1024.0 * 1024);
        var tempOk = tempMb < 250;
        items.Add(new StatusChecklistItem(
            "temp",
            $"Geçici dosyalar: {tempMb:F0} MB",
            tempOk ? "Geçici dosya boyutu düşük" : "Temizlik önerilir",
            tempOk,
            !tempOk,
            "Temizle"));

        // 11. Ekran yenileme hızı (Hz vs Max Hz)
        var disp = DisplayInfoService.GetDisplayInfo();
        if (disp.Width > 0)
        {
            var hzOk = !disp.CanIncreaseHz;
            var hzDetail = hzOk
                ? $"{disp.Width}x{disp.Height} @ {disp.CurrentHz} Hz (desteklenen en yüksek yenileme hızı aktif)"
                : $"Şu an {disp.CurrentHz} Hz kullanılıyor ancak ekranınız {disp.MaxSupportedHz} Hz destekliyor.";
            items.Add(new StatusChecklistItem(
                "display-hz",
                $"Ekran yenileme hızı: {disp.CurrentHz} Hz",
                hzDetail,
                hzOk,
                !hzOk,
                "Ekran Ayarları"));
        }

        // 12. RAM XMP / EXPO durumu (salt okunur)
        if (profile.RamXmpLikelyEnabled.HasValue)
        {
            var xmpOk = profile.RamXmpLikelyEnabled.Value;
            var genLabel = string.IsNullOrEmpty(profile.RamGeneration) ? "RAM" : profile.RamGeneration;
            var xmpDetail = xmpOk
                ? $"{genLabel} @ {profile.RamSpeedMhz} MHz (XMP/EXPO yüksek frekans aktif)"
                : $"{genLabel} @ {profile.RamSpeedMhz} MHz görünüyor — BIOS'tan XMP/EXPO açmanız FPS'i ciddi artırabilir.";
            items.Add(new StatusChecklistItem(
                "ram-xmp",
                $"Bellek Profili: {(xmpOk ? "XMP/EXPO Aktif" : "XMP/EXPO Kapalı Olabilir")}",
                xmpDetail,
                xmpOk,
                false));
        }

        // 13. Resizable BAR (ReBAR / SAM) durumu (salt okunur)
        if (profile.ResizableBarEnabled.HasValue)
        {
            var rebarOk = profile.ResizableBarEnabled.Value;
            var sizePart = profile.ResizableBarSizeMb.HasValue ? $" ({profile.ResizableBarSizeMb} MB BAR1)" : "";
            var rebarDetail = rebarOk
                ? $"Resizable BAR / SAM etkin{sizePart}."
                : $"Resizable BAR kapalı görünüyor{sizePart}; BIOS'tan Above 4G Decoding + ReBAR açmanız önerilir.";
            items.Add(new StatusChecklistItem(
                "rebar",
                $"Resizable BAR: {(rebarOk ? "Açık" : "Kapalı")}",
                rebarDetail,
                rebarOk,
                false));
        }

        // 13.5 Wi-Fi sağlığı (kablosuz bağlıysa salt okunur)
        if (profile.ActiveAdapter?.IsWifi == true)
        {
            var wifi = WifiOptimizerService.GetActiveWifiInfo();
            if (wifi.Connected)
            {
                bool wifiOk = wifi.Warnings.Count == 0;
                var detail = wifiOk
                    ? $"{wifi.Ssid} ({wifi.Band}, Kanal {wifi.Channel}, %{wifi.SignalPercent})"
                    : string.Join(" ", wifi.Warnings);
                items.Add(new StatusChecklistItem(
                    "wifi-health",
                    $"Wi-Fi Bağlantısı: {wifi.Band} • Kanal {wifi.Channel}{(wifi.IsDfsChannel ? " (DFS)" : "")}",
                    detail,
                    wifiOk,
                    false));
            }
        }

        // 14. Yeniden başlatma
        if (settings.PendingReboot)
        {
            items.Add(new StatusChecklistItem(
                "reboot",
                "Yeniden başlatma gerekiyor",
                "Bazı ayarların tam geçerli olması için bilgisayarı yeniden başlatın.",
                false,
                true,
                "Yeniden Başlat"));
        }

        return items;
    }
}
