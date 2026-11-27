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
                && t.Id is not "net-rsc-off"
                    and not "net-wifi-roam-power"
                    and not "net-wifi-pref-5ghz"
                    and not "net-wifi-bgscan-off"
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
        var healthTask = Task.Run(() => SystemHealthService.Collect());

        await Task.WhenAll(startupTask, tempBytesTask, powerTask, gameModeTask, netAppliedTask, hagsTask, privDoneTask, doSvcTask, healthTask).ConfigureAwait(false);

        var items = new List<StatusChecklistItem>();
        string FixLabel() => CoreLocalization.Pick("Düzelt", "Fix");

        // 1. RAM temizlendi
        var ramFresh = settings.LastRamCleanUtc.HasValue && (DateTime.UtcNow - settings.LastRamCleanUtc.Value).TotalMinutes < 30;
        var ramDetail = ramFresh
            ? CoreLocalization.Pick(
                $"Son temizlik: {settings.LastRamCleanUtc!.Value.ToLocalTime():HH:mm} ({settings.LastRamFreedMb:F0} MB açıldı)",
                $"Last cleaned: {settings.LastRamCleanUtc!.Value.ToLocalTime():HH:mm} ({settings.LastRamFreedMb:F0} MB freed)")
            : CoreLocalization.Pick("Son 30 dakikada RAM temizliği yapılmadı", "RAM was not cleaned in the last 30 minutes");
        items.Add(new StatusChecklistItem(
            "ram",
            CoreLocalization.Pick("RAM temizlendi", "RAM cleaned"),
            ramDetail,
            ramFresh,
            !ramFresh,
            CoreLocalization.Pick("RAM Temizle", "Clean RAM")));

        // 2. Gereksiz internet kullananlar durduruldu
        var heavyFlaggedNet = netSample?.Where(n => n.IsFlaggedBackground && n.DownloadKbPerSec + n.UploadKbPerSec > 50).ToList()
            ?? new List<NetworkProcessUsage>();
        var doSvcStopped = doSvcTask.Result;
        var netCleanOk = heavyFlaggedNet.Count == 0 && doSvcStopped;
        var netDetail = netCleanOk
            ? CoreLocalization.Pick("Arka plan indirme (DoSvc) durduruldu ve yoğun gereksiz trafik yok", "Background downloads (DoSvc) stopped and no heavy unnecessary traffic")
            : (!doSvcStopped
                ? CoreLocalization.Pick("Teslim İyileştirme (DoSvc) aktif", "Delivery Optimization (DoSvc) is active")
                : CoreLocalization.Pick($"{heavyFlaggedNet.Count} arka plan uygulaması internet kullanıyor", $"{heavyFlaggedNet.Count} background apps using internet"));
        items.Add(new StatusChecklistItem(
            "bg-net",
            CoreLocalization.Pick("Gereksiz internet kullananlar durduruldu", "Background internet traffic stopped"),
            netDetail,
            netCleanOk,
            !netCleanOk,
            FixLabel()));

        // 3. Gereksiz GPU kullanımı engellendi
        var heavyFlaggedGpu = gpuSample?.Processes.Where(p => p.IsFlaggedBackground && p.GpuPercent > 2.0).ToList()
            ?? new List<GpuProcessUsage>();
        var gpuCleanOk = heavyFlaggedGpu.Count == 0;
        var gpuDetail = gpuCleanOk
            ? CoreLocalization.Pick("Arka plan uygulamalarında yüksek GPU kullanımı yok", "No high GPU usage by background apps")
            : CoreLocalization.Pick($"{string.Join(", ", heavyFlaggedGpu.Take(2).Select(x => x.ProcessName))} GPU kullanıyor", $"{string.Join(", ", heavyFlaggedGpu.Take(2).Select(x => x.ProcessName))} using GPU");
        items.Add(new StatusChecklistItem(
            "bg-gpu",
            CoreLocalization.Pick("Gereksiz GPU kullanımı engellendi", "Background GPU usage clear"),
            gpuDetail,
            gpuCleanOk,
            !gpuCleanOk,
            CoreLocalization.Pick("GPU Sayfası", "GPU Page")));

        // 4. Güç planı
        var powerOk = powerTask.Result == TweakState.Applied;
        items.Add(new StatusChecklistItem(
            "power",
            CoreLocalization.Pick("Güç planı: Nihai / Yüksek Performans", "Power plan: Ultimate / High Performance"),
            CoreLocalization.Pick($"Aktif plan: {profile.ActivePowerPlanName}", $"Active plan: {profile.ActivePowerPlanName}"),
            powerOk,
            !powerOk,
            FixLabel()));

        // 5. Oyun Modu / Game DVR
        var gameModeOk = gameModeTask.Result;
        items.Add(new StatusChecklistItem(
            "gamemode",
            CoreLocalization.Pick("Oyun Modu açık / Game DVR kapalı", "Game Mode ON / Game DVR OFF"),
            gameModeOk
                ? CoreLocalization.Pick("Oyun Modu etkin, arka plan kaydı kapalı", "Game Mode enabled, background capture disabled")
                : CoreLocalization.Pick("Oyun Modu veya Game DVR optimize edilmemiş", "Game Mode or Game DVR not optimized"),
            gameModeOk,
            !gameModeOk,
            FixLabel()));

        // 6. Ağ optimizasyonu
        var appliedNet = netAppliedTask.Result;
        var netTweaksOk = appliedNet == applicableNet.Count;
        items.Add(new StatusChecklistItem(
            "net-tweaks",
            CoreLocalization.Pick("Ağ optimizasyonu uygulandı", "Network optimizations applied"),
            CoreLocalization.Pick($"{appliedNet}/{applicableNet.Count} ağ ayarı aktif", $"{appliedNet}/{applicableNet.Count} network tweaks active"),
            netTweaksOk,
            !netTweaksOk,
            FixLabel()));

        // 7. HAGS
        var hagsOk = hagsTask.Result == TweakState.Applied;
        items.Add(new StatusChecklistItem(
            "hags",
            CoreLocalization.Pick("GPU Zamanlama (HAGS) açık", "GPU Scheduling (HAGS) enabled"),
            hagsOk
                ? CoreLocalization.Pick("Donanım hızlandırmalı GPU zamanlaması etkin", "Hardware-accelerated GPU scheduling is active")
                : CoreLocalization.Pick("HAGS kapalı (açıldığında yeniden başlatma gerekir)", "HAGS disabled (reboot required once enabled)"),
            hagsOk,
            !hagsOk,
            FixLabel()));

        // 8. Telemetri
        var privDone = privDoneTask.Result;
        var privOk = privDone == privTweaks.Count;
        items.Add(new StatusChecklistItem(
            "telemetry",
            CoreLocalization.Pick("Telemetri kapalı", "Telemetry disabled"),
            CoreLocalization.Pick($"{privDone}/{privTweaks.Count} gizlilik/telemetri ayarı aktif", $"{privDone}/{privTweaks.Count} privacy/telemetry tweaks active"),
            privOk,
            !privOk,
            FixLabel()));

        // 9. Başlangıç programları
        var startupCount = startupTask.Result;
        items.Add(new StatusChecklistItem(
            "startup",
            CoreLocalization.Pick($"Başlangıç programları: {startupCount} aktif", $"Startup entries: {startupCount} active"),
            startupCount <= 6
                ? CoreLocalization.Pick("Başlangıç yükü makul düzeyde", "Startup load is at a healthy level")
                : CoreLocalization.Pick("Çok sayıda başlangıç programı açık", "Too many enabled startup items"),
            startupCount <= 6,
            startupCount > 6,
            CoreLocalization.Pick("Yönet", "Manage")));

        // 10. Geçici dosyalar (shader önbellekleri hariç)
        var tempMb = tempBytesTask.Result / (1024.0 * 1024);
        var tempOk = tempMb < 250;
        items.Add(new StatusChecklistItem(
            "temp",
            CoreLocalization.Pick($"Geçici dosyalar: {tempMb:F0} MB", $"Temp files: {tempMb:F0} MB"),
            tempOk
                ? CoreLocalization.Pick("Geçici dosya boyutu düşük", "Temporary folder size is low")
                : CoreLocalization.Pick("Temizlik önerilir", "Cleanup recommended"),
            tempOk,
            !tempOk,
            CoreLocalization.Pick("Temizle", "Clean")));

        // 11. Ekran yenileme hızı (Hz vs Max Hz)
        var disp = DisplayInfoService.GetDisplayInfo();
        if (disp.Width > 0)
        {
            var hzOk = !disp.CanIncreaseHz;
            var hzDetail = hzOk
                ? CoreLocalization.Pick($"{disp.Width}x{disp.Height} @ {disp.CurrentHz} Hz (desteklenen en yüksek yenileme hızı aktif)", $"{disp.Width}x{disp.Height} @ {disp.CurrentHz} Hz (highest supported refresh rate active)")
                : CoreLocalization.Pick($"Şu an {disp.CurrentHz} Hz kullanılıyor ancak ekranınız {disp.MaxSupportedHz} Hz destekliyor.", $"Currently at {disp.CurrentHz} Hz, but display supports up to {disp.MaxSupportedHz} Hz.");
            items.Add(new StatusChecklistItem(
                "display-hz",
                CoreLocalization.Pick($"Ekran yenileme hızı: {disp.CurrentHz} Hz", $"Display refresh rate: {disp.CurrentHz} Hz"),
                hzDetail,
                hzOk,
                !hzOk,
                CoreLocalization.Pick("Ekran Ayarları", "Display Settings")));
        }

        // 12. RAM XMP / EXPO durumu (salt okunur)
        if (profile.RamXmpLikelyEnabled.HasValue)
        {
            var xmpOk = profile.RamXmpLikelyEnabled.Value;
            var genLabel = string.IsNullOrEmpty(profile.RamGeneration) ? "RAM" : profile.RamGeneration;
            var xmpDetail = xmpOk
                ? CoreLocalization.Pick($"{genLabel} @ {profile.RamSpeedMhz} MHz (XMP/EXPO yüksek frekans aktif)", $"{genLabel} @ {profile.RamSpeedMhz} MHz (XMP/EXPO high frequency active)")
                : CoreLocalization.Pick($"{genLabel} @ {profile.RamSpeedMhz} MHz görünüyor — BIOS'tan XMP/EXPO açmanız FPS'i ciddi artırabilir.", $"{genLabel} @ {profile.RamSpeedMhz} MHz detected — enabling XMP/EXPO in BIOS can boost FPS significantly.");
            items.Add(new StatusChecklistItem(
                "ram-xmp",
                CoreLocalization.Pick($"Bellek Profili: {(xmpOk ? "XMP/EXPO Aktif" : "XMP/EXPO Kapalı Olabilir")}", $"Memory Profile: {(xmpOk ? "XMP/EXPO Active" : "XMP/EXPO May Be Off")}"),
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
                ? CoreLocalization.Pick($"Resizable BAR / SAM etkin{sizePart}.", $"Resizable BAR / SAM active{sizePart}.")
                : CoreLocalization.Pick($"Resizable BAR kapalı görünüyor{sizePart}; BIOS'tan Above 4G Decoding + ReBAR açmanız önerilir.", $"Resizable BAR appears off{sizePart}; enable Above 4G Decoding + ReBAR in BIOS.");
            items.Add(new StatusChecklistItem(
                "rebar",
                CoreLocalization.Pick($"Resizable BAR: {(rebarOk ? "Açık" : "Kapalı")}", $"Resizable BAR: {(rebarOk ? "Enabled" : "Disabled")}"),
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
                    ? CoreLocalization.Pick($"{wifi.Ssid} ({wifi.Band}, Kanal {wifi.Channel}, %{wifi.SignalPercent})", $"{wifi.Ssid} ({wifi.Band}, Ch {wifi.Channel}, {wifi.SignalPercent}%)")
                    : string.Join(" ", wifi.Warnings);
                items.Add(new StatusChecklistItem(
                    "wifi-health",
                    CoreLocalization.Pick($"Wi-Fi Bağlantısı: {wifi.Band} • Kanal {wifi.Channel}{(wifi.IsDfsChannel ? " (DFS)" : "")}", $"Wi-Fi Link: {wifi.Band} • Ch {wifi.Channel}{(wifi.IsDfsChannel ? " (DFS)" : "")}"),
                    detail,
                    wifiOk,
                    false));
            }
        }

        // 13.6 VBS / HVCI (salt okunur — Vanguard uyumu nedeniyle otomatik kapatılmaz)
        var health = healthTask.Result;
        if (health.HvciMemoryIntegrityEnabled.HasValue)
        {
            bool hvciOn = health.HvciMemoryIntegrityEnabled.Value;
            items.Add(new StatusChecklistItem(
                "vbs-hvci",
                CoreLocalization.Pick($"Bellek Bütünlüğü (HVCI): {(hvciOn ? "Açık" : "Kapalı")}", $"Memory Integrity (HVCI): {(hvciOn ? "Enabled" : "Disabled")}"),
                hvciOn
                    ? CoreLocalization.Pick("Vanguard/FACEIT anti-cheat ile tam uyumlu güvenlik modu etkin. Rekabetçi anti-cheat kullanmıyorsanız kapatmak %5 FPS artırabilir.", "Full Vanguard/FACEIT anti-cheat compatibility active. Disabling HVCI can yield ~5% higher FPS if not required by anti-cheat.")
                    : CoreLocalization.Pick("Maksimum oyun FPS modu etkin (HVCI kapalı). Riot Vanguard kullanıyorsanız Çekirdek Yalıtımı açık olması gerekebilir.", "Max gaming FPS mode (HVCI off). Note that Riot Vanguard may require Core Isolation on Windows 11."),
                true,
                false));
        }

        // 13.7 AMD 3D V-Cache / Chipset kontrolü (salt okunur)
        if (profile.CpuName.Contains("X3D", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(profile.AmdChipsetStatus))
        {
            bool chipsetOk = profile.AmdChipsetStatus.Contains("aktif", StringComparison.OrdinalIgnoreCase);
            items.Add(new StatusChecklistItem(
                "amd-chipset",
                CoreLocalization.Pick("AMD X3D Chipset Sürücüsü", "AMD X3D Chipset Driver"),
                profile.AmdChipsetStatus,
                chipsetOk,
                false));
        }

        // 13.8 GPU & BIOS Sürücü Yaşı (salt okunur)
        var primaryGpu = profile.Gpus.OrderByDescending(g => g.VramBytes).FirstOrDefault();
        if (primaryGpu?.DriverDate is DateTime drvDate || profile.BiosReleaseDate.HasValue)
        {
            bool gpuOld = primaryGpu?.DriverDate is DateTime gd && (DateTime.Today - gd).TotalDays > 365;
            bool biosOld = profile.BiosReleaseDate is DateTime bd && (DateTime.Today - bd).TotalDays > 730;
            bool ageOk = !gpuOld && !biosOld;
            var gpuPart = primaryGpu?.DriverDate is DateTime gDate ? $"GPU: {gDate:dd.MM.yyyy}" : "";
            var biosPart = profile.BiosReleaseDate is DateTime bDate ? $"BIOS: {bDate:dd.MM.yyyy}" : "";
            var joined = string.Join(" • ", new[] { gpuPart, biosPart }.Where(s => !string.IsNullOrEmpty(s)));
            var ageDetail = ageOk
                ? CoreLocalization.Pick($"{joined} (Güncel aralıkta)", $"{joined} (Within up-to-date window)")
                : CoreLocalization.Pick($"{joined} — 1 yıldan eski sürücü/BIOS tespit edildi, üretici güncellemesi önerilir.", $"{joined} — Driver/BIOS older than recommended window; vendor update advised.");
            items.Add(new StatusChecklistItem(
                "driver-age",
                CoreLocalization.Pick("GPU & BIOS Sürücü Tarihleri", "GPU & BIOS Driver Dates"),
                ageDetail,
                ageOk,
                false));
        }

        // 13.9 SSD TRIM Durumu (salt okunur)
        if (profile.SystemDriveIsSsd && profile.SsdTrimEnabled.HasValue)
        {
            bool trimOk = profile.SsdTrimEnabled.Value;
            items.Add(new StatusChecklistItem(
                "ssd-trim",
                CoreLocalization.Pick($"SSD TRIM: {(trimOk ? "Etkin" : "Devre Dışı")}", $"SSD TRIM: {(trimOk ? "Enabled" : "Disabled")}"),
                trimOk
                    ? CoreLocalization.Pick("NTFS SSD TRIM (DisableDeleteNotify=0) aktif.", "NTFS SSD TRIM (DisableDeleteNotify=0) is active.")
                    : CoreLocalization.Pick("SSD TRIM devre dışı görünüyor; Temizlik sekmesinden TRIM çalıştırmanız önerilir.", "SSD TRIM appears disabled; running TRIM in Cleanup is recommended."),
                trimOk,
                false));
        }

        // 14. Yeniden başlatma
        if (settings.PendingReboot)
        {
            items.Add(new StatusChecklistItem(
                "reboot",
                CoreLocalization.Pick("Yeniden başlatma gerekiyor", "Reboot required"),
                CoreLocalization.Pick("Bazı ayarların tam geçerli olması için bilgisayarı yeniden başlatın.", "Restart your PC for all pending changes to take full effect."),
                false,
                true,
                CoreLocalization.Pick("Yeniden Başlat", "Restart")));
        }

        return items;
    }
}
