using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public enum TroubleshootSymptom
{
    NetworkWifi,
    GpuGamesDisplay,
    AudioInputUsb,
    BootPowerSearch,
    AppsUpdatesBrowsers,
    RecentChanges
}

public sealed record RawSystemEvent(
    string LogName,
    string Source,
    int EventId,
    int Level,
    DateTime TimeUtc,
    string Message);

public sealed record SuspectChangeItem(
    string TweakId,
    string Title,
    string Reason,
    string Likelihood,
    DateTime CapturedAtLocal,
    bool HappenedBeforeError,
    string TargetSummary);

public sealed record DetectedSystemIssue(
    string Subsystem,
    string Source,
    int EventId,
    int OccurrenceCount,
    DateTime LastOccurredLocal,
    string Description,
    TroubleshootSymptom Symptom,
    List<SuspectChangeItem> MatchingSuspects);

public sealed record TroubleshootScanReport(
    DateTime ScannedAtLocal,
    List<DetectedSystemIssue> Issues,
    int ActiveBackupCount,
    string SummaryText);

public static class TroubleshooterService
{
    private sealed record RuleInfo(TroubleshootSymptom Symptom, int BaseRank, string TrTitle, string EnTitle, string TrReason, string EnReason);

    private static readonly Dictionary<string, RuleInfo> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        // Network & Wi-Fi
        ["net-wifi-bgscan-off"] = new(TroubleshootSymptom.NetworkWifi, 3, "Wi-Fi Arka Plan Taramasını Duraklat", "Pause Wi-Fi Background Scan", "Yeni Wi-Fi ağlarını taramayı duraklatır; başka ağa geçerken veya Wi-Fi bağlanmazsa bir numaralı şüphelidir.", "Pauses background Wi-Fi scanning; first suspect when switching or discovering Wi-Fi networks fails."),
        ["net-wifi-roam-power"] = new(TroubleshootSymptom.NetworkWifi, 3, "Wi-Fi Sürücü Roaming & Güç", "Wi-Fi Driver Roaming & Power", "Wi-Fi sürücü gelişmiş ayarlarını (roaming/power save) değiştirir; kopma veya hız düşüşü olursa geri alın.", "Modifies Wi-Fi NIC roaming/power driver flags; revert if disconnects or throughput drops occur."),
        ["net-wifi-pref-5ghz"] = new(TroubleshootSymptom.NetworkWifi, 3, "Wi-Fi 5 GHz Bandını Önceliklendir", "Wi-Fi Prefer 5 GHz Band", "5 GHz kapsama alanı zayıfsa veya bağlanamıyorsanız geri alın.", "Revert if 5 GHz range is weak or connection drops."),
        ["net-rsc-off"] = new(TroubleshootSymptom.NetworkWifi, 3, "Ağ Paketi Birleştirmeyi (RSC) Kapat", "Disable Adapter RSC", "Wi-Fi/Ethernet RSC paket birleştirmeyi kapatır; ters etki görürseniz tek tıkla geri alın.", "Disables adapter RSC; revert in one click if throughput drops."),
        ["net-wifi-power-max"] = new(TroubleshootSymptom.NetworkWifi, 1, "Wi-Fi Güç Tasarrufu Modu", "Wi-Fi Power Mode", "Wi-Fi güç planı değerini değiştirir.", "Modifies wireless power saving index."),
        ["net-adapter-power"] = new(TroubleshootSymptom.NetworkWifi, 2, "Ağ Kartı Güç Tasarrufu", "Adapter Power Management", "Ağ bağdaştırıcısı PnP uyku izinlerini değiştirir.", "Modifies adapter PnP power flags."),
        ["net-interrupt-mod"] = new(TroubleshootSymptom.NetworkWifi, 3, "Ethernet Interrupt Moderation", "Ethernet Interrupt Moderation", "Ethernet kesme denetimini kapatır; bazı anakartlarda bağlantı/hız kararsızlığı yapabilir.", "Disables wired interrupt moderation; can cause instability on some NICs."),
        ["net-flow-control-off"] = new(TroubleshootSymptom.NetworkWifi, 2, "Ethernet Akış Denetimi", "Ethernet Flow Control", "Ağ kartında pause frame akış kontrolünü kapatır.", "Disables NIC pause-frame flow control."),
        ["net-eee-off"] = new(TroubleshootSymptom.NetworkWifi, 2, "Enerji Verimli Ethernet (EEE)", "Energy-Efficient Ethernet", "Ethernet Green/EEE özelliğini kapatır.", "Disables EEE / Green Ethernet."),
        ["net-nagle"] = new(TroubleshootSymptom.NetworkWifi, 3, "Nagle Algoritması (Kablolu Ethernet)", "Nagle's Algorithm (Wired Only)", "Wi-Fi bağlantıda açıksa ping dalgalanmasını artırabilir; kablosuzda mutlaka geri alın!", "If applied on Wi-Fi, TcpAckFrequency=1 can worsen latency/jitter; revert on wireless!"),
        ["net-tcp-global"] = new(TroubleshootSymptom.NetworkWifi, 2, "TCP Genel Ayarları (CTCP/Timestamps)", "Global TCP Settings", "Windows TCP yığın parametrelerini (CTCP/Timestamps/RTO) değiştirir.", "Alters global netsh TCP congestion/timestamp parameters."),
        ["net-tcp-bbr2"] = new(TroubleshootSymptom.NetworkWifi, 2, "Windows 11 BBR2 Tıkanıklık Kontrolü", "Windows 11 BBR2 Congestion Control", "TCP tıkanıklık kontrolünü BBR2 ve MinRTO=100ms yapar; eski bir VPN veya uygulama uyumsuzsa tek tıkla CUBIC'e döner.", "Switches TCP congestion control to BBR2 with 100ms MinRTO; revert to CUBIC if any legacy VPN dislikes it."),
        ["net-tcp-bufferbloat-rx"] = new(TroubleshootSymptom.NetworkWifi, 2, "TCP Alım Penceresi Sınırlama (RX Bufferbloat)", "TCP Receive Window Limit (RX Bufferbloat)", "AutoTuning düzeyini 'restricted' yapar; uzak sunuculardan indirme hızı düştüyse 'normal'e geri alın.", "Sets TCP AutoTuning to restricted; revert to normal if distant single-stream download throughput drops."),
        ["net-qos-gaming"] = new(TroubleshootSymptom.NetworkWifi, 1, "Oyun QoS Önceliği (DSCP 46)", "Gaming QoS (DSCP 46)", "Bazı modemler DSCP 46 işaretli paketleri farklı işleyebilir.", "Some routers treat DSCP 46 packets unusually."),
        ["net-qos-bg-throttle"] = new(TroubleshootSymptom.NetworkWifi, 2, "Klip / Overlay Arka Plan QoS Sınırı (5 Mbps)", "Clip/Overlay Background QoS Cap (5 Mbps)", "Medal, Overwolf ve başlatıcıların arka plan çıkış hızını 5 Mbps + DSCP 8 ile sınırlar; klip yükleme hızı düşük gelirse geri alabilirsiniz.", "Caps Medal, Overwolf, and launcher upload bursts at 5 Mbps + DSCP 8; revert if background upload speed feels restricted."),
        ["net-throttling"] = new(TroubleshootSymptom.NetworkWifi, 1, "Ağ Kısıtlama İndeksi", "Network Throttling Index", "Multimedya ağ kısıtlamasını kaldırır.", "Removes multimedia network throttling."),
        ["net-psched"] = new(TroubleshootSymptom.NetworkWifi, 1, "QoS Bant Genişliği Rezervasyonu", "QoS Bandwidth Reserve", "Psched ilkesini sıfırlar.", "Resets Psched reserve bandwidth."),
        ["net-dns-neg-cache"] = new(TroubleshootSymptom.NetworkWifi, 1, "Hatalı DNS Önbellek Süresi", "DNS Negative Cache TTL", "Dnscache negatif TTL değerini sıfırlar.", "Sets DNS negative cache TTL to 0."),
        ["dns-custom"] = new(TroubleshootSymptom.NetworkWifi, 3, "Özel DNS & DoH Ayarı", "Custom DNS & DoH", "Özel DNS/DoH bazı okul, iş veya ISS ağlarında alan adı çözümlemesini engelleyebilir.", "Custom DNS/DoH servers may fail to resolve on captive portals or certain ISPs."),
        ["net-mtu"] = new(TroubleshootSymptom.NetworkWifi, 3, "Özel MTU Boyutu", "Custom MTU Size", "Yanlış MTU bazı sitelerin veya oyun lobilerinin yarıda takılmasına yol açabilir.", "Incorrect MTU can break TLS handshakes or game lobbies."),

        // GPU, Games & Display
        ["gpu-mpo-off"] = new(TroubleshootSymptom.GpuGamesDisplay, 3, "MPO (Multi-Plane Overlay) Kapat", "Disable MPO", "DWM OverlayTestMode ekler; titreme, Alt+Tab veya tarayıcı video donması yaparsa ilk geri alınacak ayardır.", "Modifies DWM OverlayTestMode; revert first if flickering or Alt+Tab stuttering happens."),
        ["gpu-msi-mode"] = new(TroubleshootSymptom.GpuGamesDisplay, 3, "GPU MSI Mode", "GPU MSI Mode", "Ekran kartı kesme modunu değiştirir; görüntü sürücüsü çökmesinde kontrol edin.", "Alters GPU PCI interrupt signaling; check if display driver crashes occur."),
        ["gpu-tdr-delay"] = new(TroubleshootSymptom.GpuGamesDisplay, 1, "GPU TDR Zaman Aşımı", "GPU TDR Delay", "Sürücü kurtarma süresini uzatır.", "Extends GPU TDR recovery timeout."),
        ["gpu-vrr-opt"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Pencereli VRR Optimizasyonu", "Windowed VRR Optimization", "Pencereli oyunlarda G-Sync/FreeSync davranışını değiştirir.", "Changes windowed VRR swap-effect behavior."),
        ["pc-fso-off"] = new(TroubleshootSymptom.GpuGamesDisplay, 3, "Tam Ekran İyileştirmeleri Kapalı", "Global FSO Disabled", "Tüm oyunlarda Alt+Tab yavaşlaması veya siyah ekran yaşanırsa geri alın.", "Disables Fullscreen Optimizations globally; revert if Alt+Tab stalls or black screens appear."),
        ["pc-windowed-opt"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Pencereli Oyun Optimizasyonu", "Windowed Game Opt", "DX10/11 pencereli oyun sunum modelini değiştirir.", "Modifies DirectX windowed presentation behavior."),
        ["pc-hags"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Donanım Hızlandırmalı GPU Zamanlama (HAGS)", "Hardware GPU Scheduling (HAGS)", "Bazı GPU/sürücü sürümlerinde veya VR/kayıt uygulamalarında takılma yapabilir.", "Can occasionally stutter in capture software or older drivers."),
        ["pc-gamedvr"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Game DVR Kapalı", "Game DVR Disabled", "Xbox kayıt ve klip alma özelliğini kapatır.", "Disables Game DVR background recording."),
        ["pc-gamebar-off"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Xbox Game Bar Kapalı", "Xbox Game Bar Disabled", "Win+G veya Xbox davet bildirimleri açılmıyorsa geri alın.", "Disables Xbox Game Bar triggers; revert if Win+G invites don't appear."),
        ["gpu-pref"] = new(TroubleshootSymptom.GpuGamesDisplay, 2, "Oyun/Uygulama GPU Tercihi", "Per-App GPU Preference", "Seçili uygulamanın hangi GPU'da çalışacağını değiştirir.", "Forces High Performance or Power Saving GPU per exe."),
        ["game-compat"] = new(TroubleshootSymptom.GpuGamesDisplay, 3, "Oyun Bazlı FSO/DPI Geçersiz Kılma", "Per-Game FSO/DPI Override", "Bir oyunda siyah ekran, çözünürlük taşması veya DPI bozulması olursa bu kaydı geri alın.", "If a game has scaling or black-screen issues, revert this override."),
        ["gpu-nv-telemetry"] = new(TroubleshootSymptom.GpuGamesDisplay, 1, "NVIDIA Telemetri Hizmeti", "NVIDIA Telemetry Service", "NVIDIA telemetri hizmetini kapatır.", "Disables NvTelemetryContainer."),

        // Audio, Input & USB
        ["pc-mouse-raw"] = new(TroubleshootSymptom.AudioInputUsb, 3, "Fare İvmelenmesini Kapat", "Disable Mouse Acceleration", "Fare hız/ivme hissiyatı garip geliyorsa tek tıkla eski Windows ayarına döner.", "Revert if pointer feel or desktop cursor curve feels unfamiliar."),
        ["pc-keyboard-fast"] = new(TroubleshootSymptom.AudioInputUsb, 2, "Klavye Tekrar Hızı", "Keyboard Repeat Rate", "Tuş basılı tutunca karakterlerin hızlı tekrar etmesine veya PrintScreen/Ekran Görüntüsü tuşunun çift algılanmasına yol açabilir.", "May cause fast key repeat or double-trigger PrintScreen/screenshot."),
        ["pc-usb-suspend"] = new(TroubleshootSymptom.AudioInputUsb, 2, "USB Seçici Askıya Alma Kapalı", "USB Selective Suspend Off", "USB uyku ilkesini değiştirir.", "Disables AC USB selective suspend."),
        ["pc-audio-ducking-off"] = new(TroubleshootSymptom.AudioInputUsb, 3, "İletişim Ses Kısma Kapalı", "Audio Ducking Disabled", "Discord/arama sırasında sesin otomatik kısılmasını kapatır; eski davranışı isterseniz geri alın.", "Stops Windows from lowering game volume during calls; revert to restore auto-ducking."),
        ["pc-timer-global"] = new(TroubleshootSymptom.AudioInputUsb, 2, "Global 0.5ms Zamanlayıcı", "Global 0.5ms Timer", "Sistem zamanlayıcı isteklerini değiştirir; nadir ses çatırtısı veya pil tüketimi durumunda geri alın.", "Modifies global timer requests; revert if audio crackle or extra power draw occurs."),

        // Boot, Power, CPU & Search
        ["pc-power-plan"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Nihai / Yüksek Performans Güç Planı", "Ultimate / High Perf Plan", "İşlemci boşta sıcaklığı veya fan sesi artarsa önceki dengeli plana döner.", "May raise idle CPU clocks/fan noise; reverts to your original power scheme."),
        ["pc-core-parking"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Çekirdek Park Etme Kapalı", "Core Parking Disabled", "Tüm çekirdekleri uyanık tutar (sıcaklık/güç tüketimini hafif artırabilir).", "Keeps all cores unparked; slightly higher idle power."),
        ["pc-power-throttling-off"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Windows Güç Kısıtlama Kapalı", "Power Throttling Off", "Intel hibrit (P+E) veya laptop işlemcilerde pil ve ısıyı etkileyebilir.", "Disables Thread Power Throttling; may affect hybrid CPU efficiency or laptop battery."),
        ["pc-fast-startup-off"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Hızlı Başlatma Kapalı", "Fast Startup Off", "Bilgisayar kapanıp açılırken birkaç saniye daha yavaş başlayabilir.", "Cold boot may take a few seconds longer (cleaner kernel state)."),
        ["pc-hibernation-off"] = new(TroubleshootSymptom.BootPowerSearch, 3, "Hazırda Bekletme Kapalı", "Hibernation Disabled", "Uyku/Hazırda Bekletme seçenekleri kaybolduysa bunu geri alın.", "Removes Hibernate option and hiberfil.sys; revert to re-enable."),
        ["pc-pcie-aspm"] = new(TroubleshootSymptom.BootPowerSearch, 2, "PCIe ASPM Kapalı", "PCIe ASPM Disabled", "PCIe güç tasarrufunu kapatır.", "Disables PCIe link state power management."),
        ["pc-disk-idle-off"] = new(TroubleshootSymptom.BootPowerSearch, 1, "Disk Boşta Uyku Kapalı", "Disk Idle Timeout Off", "AC güçte disk kapanma süresini sıfırlar.", "Disables AC disk idle spindown."),
        ["pc-sysmain"] = new(TroubleshootSymptom.BootPowerSearch, 2, "SysMain Hizmeti Kapalı", "SysMain Service Off", "Uygulama ön yükleme önbelleğini kapatır.", "Disables SysMain prefetch service."),
        ["pc-wsearch"] = new(TroubleshootSymptom.BootPowerSearch, 3, "Windows Search (WSearch) Kapalı", "Windows Search Disabled", "Başlat menüsü veya Dosya Gezgini araması çalışmıyor/yavaşsa bunu geri alın!", "If Start menu or Outlook/File Explorer search stops finding files, revert this!"),
        ["pc-ntfs-perf"] = new(TroubleshootSymptom.BootPowerSearch, 1, "NTFS LastAccess / 8.3", "NTFS Performance", "Eski (16-bit/legacy) yazılımlar kısa 8.3 yol adlarına ihtiyaç duyarsa geri alın.", "Legacy installers needing 8.3 short paths may care."),
        ["pc-win32priority"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Win32PrioritySeparation = 0x26", "Win32PrioritySeparation", "Arka plan ses/yayın uygulaması (OBS vb.) takılıyorsa orijinal zaman dilimine dönün.", "Can starve background encoders like OBS if CPU is maxed."),
        ["pc-mmcss-games"] = new(TroubleshootSymptom.BootPowerSearch, 2, "MMCSS Oyun Önceliği", "MMCSS Gaming Profile", "Multimedya zamanlayıcı ayrımını değiştirir.", "Adjusts Multimedia Class Scheduler responsiveness."),
        ["pc-visual-fx"] = new(TroubleshootSymptom.BootPowerSearch, 2, "Görsel Efektler Performansa", "Visual Effects Performance", "Pencere gölge ve sürükleme efektleri kaybolduysa geri alın.", "Disables window animations/shadows."),

        // Apps, Updates & Browsers
        ["pc-edge-bg-off"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 2, "Edge Arka Plan Politikası", "Edge Background Policy", "Edge eklentileri veya hızlı açılış çalışmıyorsa geri alın.", "Disables Edge Startup Boost and background apps."),
        ["pc-browser-bg-off"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 2, "Chrome/Brave Arka Plan Politikası", "Chrome/Brave Background Policy", "Tarayıcı kapalıyken bildirim gelmiyorsa bunu geri alın.", "Prevents Chrome/Brave background notifications after window close."),
        ["pc-bg-apps"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 3, "Arka Plan UWP Uygulamaları Kapalı", "Background UWP Apps Off", "Windows 11 Ekran Alıntısı Aracı (Snipping Tool) ilk denemede ekran görüntüsü almayabilir; ayrıca Store bildirimlerini durdurur.", "Can break Windows 11 Snipping Tool first-shot capture and Store app background notifications."),
        ["pc-wu-no-drivers"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 3, "Windows Update Sürücü Engeli", "Exclude WU Drivers", "Windows Update üzerinden sürücü inmiyorsa bunu geri alın.", "Blocks automatic driver updates via Windows Update."),
        ["pc-delivery-opt-off"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 1, "Update P2P Paylaşımı Kapalı", "Delivery Optimization Off", "P2P güncelleme paylaşımını kapatır.", "Disables Windows Update P2P uploads."),
        ["pc-widgets-search-off"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 2, "Widgets & Web Araması Kapalı", "Widgets & Web Search Off", "Görev çubuğu Widgets veya Başlat internet araması kaybolduysa geri alın.", "Hides Widgets and disables Start web search."),
        ["startup-task"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 3, "Zamanlanmış Başlangıç Görevi", "Scheduled Startup Task", "Bir uygulamanın güncelleyicisi veya yardımcı servisi açılışta çalışmıyorsa geri açın.", "Re-enable if an app launcher or updater stops auto-starting."),
        ["dev-defender-exclusions"] = new(TroubleshootSymptom.AppsUpdatesBrowsers, 2, "Defender Geliştirici Dışlaması", "Defender Dev Exclusions", "Eklenen proje klasörü Defender muafiyetlerini kaldırır.", "Removes OptiCore-added Defender exclusions.")
    };

    public static List<SuspectChangeItem> GetSuspectsForSymptom(TroubleshootSymptom symptom)
    {
        var backups = BackupStore.GetAllBackups();
        return BuildSuspectsFromBackups(symptom, backups, matchedErrorTimesUtc: null);
    }

    public static async Task<TroubleshootScanReport> ScanSystemErrorsAsync(int hoursBack = 24, CancellationToken ct = default)
    {
        var events = await Task.Run(() => ReadWindowsEventLogs(hoursBack, ct), ct).ConfigureAwait(false);
        var backups = BackupStore.GetAllBackups();
        return AnalyzeEventEntries(events, backups);
    }

    internal static TroubleshootScanReport AnalyzeEventEntries(
        IEnumerable<RawSystemEvent> events,
        IReadOnlyList<BackupSummaryRow> backups)
    {
        var grouped = new Dictionary<(string Source, int EventId, TroubleshootSymptom Symptom), List<RawSystemEvent>>();

        foreach (var ev in events)
        {
            var (subsystem, symptom, desc) = ClassifyEvent(ev);
            if (string.IsNullOrEmpty(subsystem))
                continue;

            var key = (ev.Source, ev.EventId, symptom);
            if (!grouped.TryGetValue(key, out var list))
            {
                list = new List<RawSystemEvent>();
                grouped[key] = list;
            }
            list.Add(ev);
        }

        var issues = new List<DetectedSystemIssue>();
        foreach (var (key, list) in grouped)
        {
            var latest = list.OrderByDescending(e => e.TimeUtc).First();
            var (subsystem, symptom, defaultDesc) = ClassifyEvent(latest);
            var minTimeUtc = list.Min(e => e.TimeUtc);
            var suspects = BuildSuspectsFromBackups(symptom, backups, minTimeUtc);

            var msg = string.IsNullOrWhiteSpace(latest.Message)
                ? defaultDesc
                : TruncateSingleLine(latest.Message, 140);

            if (msg.Contains("0x80073d02", StringComparison.OrdinalIgnoreCase))
                msg += CoreLocalization.Pick(" — Uygulama açıkken Store güncellemesi ertelendi (zararsız)", " — Store update deferred while app was open (harmless)");
            else if (key.Source.Contains("BTHUSB", StringComparison.OrdinalIgnoreCase))
                msg += CoreLocalization.Pick(" — Bluetooth USB uyku/uyanma uyarısı (genellikle zararsız)", " — Bluetooth USB sleep/wake warning (usually benign)");

            issues.Add(new DetectedSystemIssue(
                subsystem,
                key.Source,
                key.EventId,
                list.Count,
                latest.TimeUtc.ToLocalTime(),
                msg,
                symptom,
                suspects));
        }

        var ordered = issues
            .OrderByDescending(i => i.MatchingSuspects.Any(s => s.HappenedBeforeError))
            .ThenByDescending(i => i.LastOccurredLocal)
            .Take(20)
            .ToList();

        var backupTweakCount = backups
            .Select(b => b.TweakId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        string summary;
        if (ordered.Count == 0)
        {
            summary = CoreLocalization.Pick(
                $"Son 24 saatte kritik donanım, ağ veya ekran sürücüsü hatası bulunmadı ({backupTweakCount} aktif OptiCore değişikliği kayıtlı).",
                $"No critical hardware, network, or display driver errors found in the last 24h ({backupTweakCount} active OptiCore changes tracked).");
        }
        else
        {
            var linkedCount = ordered.Count(i => i.MatchingSuspects.Count > 0);
            summary = CoreLocalization.Pick(
                $"{ordered.Count} sistem uyarısı/hatası bulundu ({linkedCount} tanesi aktif OptiCore değişiklikleriyle eşleşiyor).",
                $"Found {ordered.Count} system errors/warnings ({linkedCount} correlate with active OptiCore changes).");
        }

        return new TroubleshootScanReport(DateTime.Now, ordered, backupTweakCount, summary);
    }

    private static List<SuspectChangeItem> BuildSuspectsFromBackups(
        TroubleshootSymptom symptom,
        IReadOnlyList<BackupSummaryRow> backups,
        DateTime? matchedErrorTimesUtc)
    {
        var groupedByTweak = backups
            .Where(b => !string.IsNullOrWhiteSpace(b.TweakId))
            .GroupBy(b => b.TweakId, StringComparer.OrdinalIgnoreCase);

        var items = new List<(int Score, SuspectChangeItem Item)>();
        foreach (var grp in groupedByTweak)
        {
            var tweakId = grp.Key;
            var latestLocal = grp.Max(g => g.CapturedAtLocal);
            var earliestUtc = grp.Min(g => g.CapturedAtLocal.ToUniversalTime());
            var targets = string.Join(", ", grp.Select(g => g.Target).Distinct().Take(2));

            Rules.TryGetValue(tweakId, out var rule);
            if (symptom != TroubleshootSymptom.RecentChanges)
            {
                if (rule == null || rule.Symptom != symptom)
                    continue;
            }

            bool beforeErr = matchedErrorTimesUtc.HasValue && earliestUtc <= matchedErrorTimesUtc.Value;
            int rank = rule?.BaseRank ?? 1;
            if (beforeErr) rank += 3;

            string title = rule != null
                ? CoreLocalization.Pick(rule.TrTitle, rule.EnTitle)
                : ResolveCatalogTitle(tweakId);

            string reason = rule != null
                ? CoreLocalization.Pick(rule.TrReason, rule.EnReason)
                : CoreLocalization.Pick("OptiCore ile değiştirilmiş kayıtlı sistem ayarı.", "System setting modified via OptiCore.");

            string likelihood = (beforeErr, rank) switch
            {
                (true, >= 5) => CoreLocalization.Pick("Çok Yüksek (Hata Öncesi)", "Very High (Pre-Error)"),
                (_, >= 3) => CoreLocalization.Pick("Yüksek", "High"),
                (_, 2) => CoreLocalization.Pick("Orta", "Medium"),
                _ => CoreLocalization.Pick("Düşük", "Low")
            };

            items.Add((rank, new SuspectChangeItem(tweakId, title, reason, likelihood, latestLocal, beforeErr, targets)));
        }

        return items
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Item.CapturedAtLocal)
            .Select(x => x.Item)
            .ToList();
    }

    public static bool RevertChangeById(string tweakId)
    {
        if (string.IsNullOrWhiteSpace(tweakId)) return false;

        if (tweakId.Equals("dns-custom", StringComparison.OrdinalIgnoreCase))
        {
            return PingTester.RevertDnsServers(forceResetToDhcp: false);
        }
        if (tweakId.Equals("net-mtu", StringComparison.OrdinalIgnoreCase))
        {
            NetworkDiagnostics.RevertMtu();
            return true;
        }
        if (tweakId.Equals("startup-task", StringComparison.OrdinalIgnoreCase))
        {
            var rows = BackupStore.GetBackupsForTweak("startup-task");
            foreach (var r in rows)
            {
                if (r.BackupKey.StartsWith("startup-task::", StringComparison.OrdinalIgnoreCase))
                {
                    var taskPath = r.BackupKey["startup-task::".Length..];
                    var action = string.Equals(r.OriginalState, "disabled", StringComparison.OrdinalIgnoreCase) ? "/DISABLE" : "/ENABLE";
                    ProcessRunner.RunSync("schtasks", $"/Change /TN \"{taskPath}\" {action}", 8000);
                    BackupStore.PopCustomBackup(r.BackupKey);
                }
            }
            return rows.Count > 0;
        }

        var tweak = TweakCatalog.All.FirstOrDefault(t => t.Id.Equals(tweakId, StringComparison.OrdinalIgnoreCase));
        if (tweak != null)
        {
            tweak.Revert();
            foreach (var remaining in BackupStore.GetBackupsForTweak(tweakId))
            {
                try
                {
                    BackupStore.RestoreSingleBackupRow(remaining);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Eski yedek satırı geri yüklenemedi, kayıttan düşülüyor ({remaining.Target}): {ex.Message}");
                    BackupStore.RemoveBackupRow(remaining);
                }
            }
            AppLogger.Info($"Sorun Dedektifi tekil geri alma (katalog): {tweakId}");
            return true;
        }

        var fallbackRows = BackupStore.GetBackupsForTweak(tweakId);
        bool any = false;
        foreach (var row in fallbackRows)
        {
            if (BackupStore.RestoreSingleBackupRow(row))
                any = true;
        }
        if (any)
            AppLogger.Info($"Sorun Dedektifi tekil geri alma (yedek): {tweakId}");
        return any;
    }

    public static string? RevertLastChange()
    {
        var last = BackupStore.GetMostRecentBackupChange();
        if (last == null) return null;
        RevertChangeById(last.Value.TweakId);
        return ResolveCatalogTitle(last.Value.TweakId);
    }

    public static int RevertRecentChanges(TimeSpan window)
    {
        var ids = BackupStore.GetRecentTweakIds(window);
        int count = 0;
        foreach (var id in ids)
        {
            try
            {
                if (RevertChangeById(id))
                    count++;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Son değişiklik geri alınırken uyarı ({id}): {ex.Message}");
            }
        }
        return count;
    }

    private static string ResolveCatalogTitle(string tweakId)
    {
        if (Rules.TryGetValue(tweakId, out var r))
            return CoreLocalization.Pick(r.TrTitle, r.EnTitle);
        return TweakCatalog.All.FirstOrDefault(t => t.Id.Equals(tweakId, StringComparison.OrdinalIgnoreCase))?.Title ?? tweakId;
    }

    private static (string Subsystem, TroubleshootSymptom Symptom, string DefaultDesc) ClassifyEvent(RawSystemEvent ev)
    {
        var src = ev.Source ?? "";
        if (src.Contains("Display", StringComparison.OrdinalIgnoreCase)
            || src.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase)
            || src.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase)
            || src.Contains("igfx", StringComparison.OrdinalIgnoreCase)
            || src.Contains("dxgkrnl", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Ekran Kartı / Görüntü", "Display / GPU"), TroubleshootSymptom.GpuGamesDisplay,
                CoreLocalization.Pick("Görüntü sürücüsü yanıt vermeyi durdurdu veya sıfırlandı.", "Display driver stopped responding or reset."));
        }

        if (src.Contains("WLAN", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Netwtw", StringComparison.OrdinalIgnoreCase)
            || src.Contains("rtwlan", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Tcpip", StringComparison.OrdinalIgnoreCase)
            || src.Contains("DNS Client", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Ndis", StringComparison.OrdinalIgnoreCase)
            || src.Contains("e2f", StringComparison.OrdinalIgnoreCase)
            || src.Contains("rt640", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Ağ / Wi-Fi", "Network / Wi-Fi"), TroubleshootSymptom.NetworkWifi,
                CoreLocalization.Pick("Ağ bağdaştırıcısı veya DNS/TCP bağlantısında uyarı.", "Network adapter or DNS/TCP connectivity warning."));
        }

        if (src.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) && ev.EventId == 41
            || src.Contains("BugCheck", StringComparison.OrdinalIgnoreCase)
            || src.Contains("WHEA", StringComparison.OrdinalIgnoreCase)
            || src.Contains("disk", StringComparison.OrdinalIgnoreCase)
            || src.Contains("stornvme", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Güç / Çekirdek / Disk", "Power / Kernel / Disk"), TroubleshootSymptom.BootPowerSearch,
                CoreLocalization.Pick("Sistem güç, çekirdek veya disk alt sisteminde kritik olay.", "Critical power, kernel, or storage event."));
        }

        if (src.Contains("USB", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Audio", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Ses / USB Çevre Birimi", "Audio / USB Device"), TroubleshootSymptom.AudioInputUsb,
                CoreLocalization.Pick("USB veya ses alt sisteminde uyarı.", "USB or audio subsystem warning."));
        }

        if (src.Contains("Application Error", StringComparison.OrdinalIgnoreCase)
            || src.Contains("Application Hang", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Uygulama Çökmesi", "App Crash"), TroubleshootSymptom.GpuGamesDisplay,
                CoreLocalization.Pick("Bir uygulama veya oyun beklenmedik şekilde kapandı.", "An application or game crashed or hung."));
        }

        if (src.Contains("WindowsUpdate", StringComparison.OrdinalIgnoreCase)
            || src.Contains("WSearch", StringComparison.OrdinalIgnoreCase))
        {
            return (CoreLocalization.Pick("Windows Update / Arama", "Windows Update / Search"), TroubleshootSymptom.AppsUpdatesBrowsers,
                CoreLocalization.Pick("Güncelleme veya arama servisinde uyarı.", "Update or Search service warning."));
        }

        return ("", TroubleshootSymptom.RecentChanges, "");
    }

    private static List<RawSystemEvent> ReadWindowsEventLogs(int hoursBack, CancellationToken ct)
    {
        var result = new List<RawSystemEvent>();
        long ms = Math.Max(1, hoursBack) * 3600L * 1000L;

        foreach (var logName in new[] { "System", "Application" })
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var query = $"\"*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= {ms}]]]\"";
                var res = ProcessRunner.RunSync("wevtutil", $"qe {logName} /q:{query} /c:45 /rd:true /f:xml", 8000, useUtf8: true);
                if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                    continue;

                var wrapped = $"<Events>{res.StdOut}</Events>";
                var doc = XDocument.Parse(wrapped);
                XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";

                foreach (var ev in doc.Descendants(ns + "Event").Concat(doc.Descendants("Event")).Distinct())
                {
                    var sys = ev.Element(ns + "System") ?? ev.Element("System");
                    if (sys == null) continue;

                    var provider = sys.Element(ns + "Provider") ?? sys.Element("Provider");
                    var source = provider?.Attribute("Name")?.Value ?? "";
                    var eventIdText = (sys.Element(ns + "EventID") ?? sys.Element("EventID"))?.Value ?? "0";
                    var levelText = (sys.Element(ns + "Level") ?? sys.Element("Level"))?.Value ?? "3";
                    var timeNode = sys.Element(ns + "TimeCreated") ?? sys.Element("TimeCreated");
                    var timeAttr = timeNode?.Attribute("SystemTime")?.Value ?? "";

                    int.TryParse(eventIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var eventId);
                    int.TryParse(levelText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level);
                    if (!DateTime.TryParse(timeAttr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var timeUtc))
                        timeUtc = DateTime.UtcNow;

                    var msgParts = (ev.Element(ns + "EventData") ?? ev.Element("EventData"))
                        ?.Elements()
                        .Select(e => e.Value?.Trim())
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        .Take(2)
                        .ToList();
                    var msg = msgParts != null && msgParts.Count > 0 ? string.Join(" ", msgParts) : "";

                    result.Add(new RawSystemEvent(logName, source, eventId, level, timeUtc, msg));
                }
            }
            catch { }
        }

        return result;
    }

    private static string TruncateSingleLine(string text, int maxLen)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= maxLen ? single : single[..maxLen] + "...";
    }
}
