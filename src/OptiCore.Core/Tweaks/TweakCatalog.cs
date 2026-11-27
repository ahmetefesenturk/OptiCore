using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

public static class TweakCatalog
{
    public const string UltimatePlanTemplateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    public const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly Lazy<List<ITweak>> LazyAll = new(BuildAll);
    public static IReadOnlyList<ITweak> All => LazyAll.Value;

    public static IEnumerable<ITweak> ForCategory(TweakCategory cat, SystemProfile profile)
        => All.Where(t => t.Category == cat && t.Applicable(profile));

    public static void RevertAllTweaks()
    {
        foreach (var tweak in All)
        {
            try
            {
                if (tweak.GetState() == TweakState.Applied || BackupStore.HasBackupForTweak(tweak.Id))
                    tweak.Revert();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Geri alma uyarısı ({tweak.Id}): {ex.Message}");
            }
        }
        Services.NetworkMonitor.ResumeBackgroundDownloads();
        Services.PingTester.RevertDnsServers();
        foreach (var blockedExe in Services.NetworkMonitor.GetOptiCoreBlockedExeNames())
        {
            Services.NetworkMonitor.UnblockProcessOutbound(blockedExe);
        }
        foreach (var gameExe in SettingsStore.Load().MyGameExes.ToList())
        {
            BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", gameExe);
        }
        AppLogger.Info("Tüm optimizasyon ayarları geri alındı.");
    }

    private static List<ITweak> BuildAll()
    {
        var list = new List<ITweak>();

        // ================= PC HIZLANDIR =================
        list.Add(BuildPowerPlanTweak());
        list.Add(BuildCoreParkingTweak());

        list.Add(new RegistryTweak(
            "pc-gamemode",
            "Windows Oyun Modu",
            "Oyun çalışırken arka plan görevlerini azaltıp CPU/GPU önceliğini oyuna verir.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "pc-gamedvr",
            "Game DVR / Arka Plan Kaydını Kapat",
            "Oyunlarda sürekli arka plan video kaydını kapatarak FPS düşüşünü önler.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", RegistryValueKind.DWord, 0)
            }));

        list.Add(new RegistryTweak(
            "pc-hags",
            "Donanım Hızlandırmalı GPU Zamanlaması (HAGS)",
            "GPU bellek yönetimini ekran kartına devrederek gecikmeyi azaltır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            true,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", RegistryValueKind.DWord, 2)
            }));

        list.Add(new RegistryTweak(
            "pc-mmcss-games",
            "MMCSS Oyun Önceliği Profili",
            "Multimedya Zamanlayıcısında oyunların CPU, GPU ve I/O önceliğini en üste çıkarır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", RegistryValueKind.DWord, 10),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority", RegistryValueKind.DWord, 8),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", RegistryValueKind.DWord, 6),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category", RegistryValueKind.String, "High"),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "SFIO Priority", RegistryValueKind.String, "High")
            }));

        list.Add(new RegistryTweak(
            "pc-win32priority",
            "İşlemci Öncelik Ayrımı (Win32PrioritySeparation = 0x26)",
            "Ön plandaki oyun ve aktif pencereye kısa, hızlı CPU zaman dilimleri ayırır.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", RegistryValueKind.DWord, 0x26)
            }));

        list.Add(new RegistryTweak(
            "pc-visual-fx",
            "Görsel Efektleri Performansa Ayarla",
            "Yazı tipi yumuşatmayı koruyarak gereksiz pencere animasyonlarını ve gölgeleri kapatır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", RegistryValueKind.DWord, 2),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Control Panel\Desktop", "FontSmoothing", RegistryValueKind.String, "2")
            }));

        list.Add(new RegistryTweak(
            "pc-bg-apps",
            "Arka Plan UWP Uygulamalarını Kapat",
            "Kullanmadığınız mağaza uygulamalarının arka planda RAM ve CPU harcamasını engeller.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "pc-startup-delay",
            "Başlangıç Uygulaması Gecikmesini Kaldır",
            "Oturum açılışında Windows'un başlangıç programlarını bekletme süresini sıfırlar.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", RegistryValueKind.DWord, 0)
            }));

        list.Add(new ServiceTweak(
            "pc-sysmain",
            "SysMain (Superfetch) Hizmetini Kapat (SSD)",
            "SSD disklerde gereksiz arka plan önbellekleme disk ve RAM kullanımını azaltır.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            "SysMain",
            desiredStartMode: 4,
            defaultRevertStartMode: 2,
            applicable: p => p.SystemDriveIsSsd));

        list.Add(new ServiceTweak(
            "pc-wsearch",
            "Windows Arama Dizinlemeyi (WSearch) Kapat",
            "Sürekli dosya tarayan Windows Search hizmetini kapatır (Başlat araması yavaşlayabilir).",
            TweakCategory.Pc,
            TweakRisk.Gelismis,
            "WSearch",
            desiredStartMode: 4,
            defaultRevertStartMode: 2,
            warningNote: "Dosya ve Başlat aramaları yavaşlayabilir."));

        list.Add(new RegistryTweak(
            "pc-fso-off",
            "Tam Ekran İyileştirmelerini Genel Olarak Kapat",
            "Eski/DX11 oyunlarda DWM gecikmesini azaltmak için tam ekran iyileştirmelerini kapatır.",
            TweakCategory.Pc,
            TweakRisk.Gelismis,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", RegistryValueKind.DWord, 2)
            },
            warningNote: "Bazı oyunlarda Alt+Tab geçişi yavaşlayabilir."));

        list.Add(BuildWindowedGameOptTweak());
        list.Add(BuildPowerSettingAcZeroTweak(
            id: "pc-usb-suspend",
            title: "USB Seçici Askıya Almayı Kapat (Prizde)",
            description: "Oyun faresi, klavye ve kulaklık USB portlarının güç tasarrufu için uyutulmasını önler.",
            risk: TweakRisk.Guvenli,
            subGroupGuid: "2a737441-1930-4402-8d77-b2bebba308a3",
            settingGuid: "48e6b7a6-50f5-4782-a5d4-53bb8f07e226",
            defaultRevertAcValue: 1));

        list.Add(BuildPowerSettingAcZeroTweak(
            id: "pc-pcie-aspm",
            title: "PCIe Güç Tasarrufunu (ASPM) Kapat (Prizde)",
            description: "Ekran kartı ve NVMe SSD PCIe bağlantılarının güç tasarruf moduna girmesini engeller.",
            risk: TweakRisk.Orta,
            subGroupGuid: "501a4d13-42af-4429-9fd1-a8218c268e20",
            settingGuid: "ee12f906-d277-404b-b6da-e5fa1a576df5",
            defaultRevertAcValue: 1));

        list.Add(BuildHibernationOffTweak());

        list.Add(new RegistryTweak(
            "pc-timer-global",
            "Global 0.5ms Zamanlayıcı İsteğini Aç (Win 11)",
            "Windows 11'de yüksek hassasiyetli zamanlayıcı isteklerinin sistem genelinde geçerli olmasını sağlar.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            true,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "pc-edge-bg-off",
            "Edge Arka Plan ve Başlangıç Hızlandırmasını Kapat",
            "Microsoft Edge'in kapalıyken arka planda RAM ve VRAM tüketmesini durdurur.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", RegistryValueKind.DWord, 0)
            }));

        list.Add(new RegistryTweak(
            "pc-widgets-search-off",
            "Widgets ve Başlat Web Aramasını Kapat",
            "Görev çubuğu Widgets düğmesini kaldırır ve Başlat menüsü aramasını hızlandırır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", RegistryValueKind.DWord, 1)
            }));

        list.Add(BuildNtfsPerfTweak());

        list.Add(new RegistryTweak(
            "pc-wu-no-drivers",
            "Windows Update Sürücü Güncellemesini Kapat",
            "Windows Update'in ekran kartı ve donanım sürücülerini otomatik değiştirip bozmasını engeller.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "pc-delivery-opt-off",
            "Windows Update P2P Paylaşımını Kapat",
            "Teslim İyileştirme P2P yükleme paylaşımını kapatarak oyun sırasında ani ping sıçramalarını önler.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", RegistryValueKind.DWord, 0)
            }));

        list.Add(new RegistryTweak(
            "pc-power-throttling-off",
            "Windows Güç Kısıtlamasını (Power Throttling) Kapat",
            "İşlemci çekirdeklerinin Windows tarafından otomatik hız kısıtlamasına girmesini engeller.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            true,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "pc-fast-startup-off",
            "Hızlı Başlatmayı (Fast Startup) Kapat",
            "Kapatıp açarken çekirdeğin temiz başlamasını sağlayarak RAM şişmesi ve sürücü takılmalarını önler.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", RegistryValueKind.DWord, 0)
            }));

        // ================= GİZLİLİK / TELEMETRİ =================
        list.Add(new ServiceTweak(
            "priv-diagtrack",
            "DiagTrack Telemetri Hizmetini Kapat",
            "Windows kullanım verilerini Microsoft'a gönderen telemetri hizmetini devre dışı bırakır.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            "DiagTrack",
            desiredStartMode: 4,
            defaultRevertStartMode: 2));

        list.Add(new ServiceTweak(
            "priv-dmwappush",
            "WAP Push Telemetri Yönlendirme Hizmetini Kapat",
            "Telemetri veri toplama yardımcı hizmetini (dmwappushservice) devre dışı bırakır.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            "dmwappushservice",
            desiredStartMode: 4,
            defaultRevertStartMode: 3));

        list.Add(new RegistryTweak(
            "priv-allow-telemetry",
            "Sistem Telemetrisini En Aza İndir",
            "Windows veri toplama ilkesini minimum düzeye (0) çeker.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 0)
            }));

        list.Add(new RegistryTweak(
            "priv-advertising-id",
            "Reklam Kimliğini Kapat",
            "Uygulamaların reklam amaçlı izleme kimliği kullanmasını devre dışı bırakır.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", RegistryValueKind.DWord, 0)
            }));

        list.Add(new RegistryTweak(
            "priv-content-delivery",
            "Windows Öneri ve Sessiz Uygulama Kurulumlarını Kapat",
            "Başlat ve kilit ekranındaki öneri/reklamları ve sessiz uygulama indirmelerini durdurur.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353694Enabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-353696Enabled", RegistryValueKind.DWord, 0),
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", RegistryValueKind.DWord, 0)
            }));

        list.Add(BuildTelemetryScheduledTasksTweak());

        list.Add(new RegistryTweak(
            "priv-copilot-off",
            "Windows Copilot Politikasını Kapat",
            "Yerleşik Windows Copilot bileşenini ve arka plan tetikleyicilerini resmi grup ilkesiyle kapatır.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.CurrentUser, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1),
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1)
            }));

        // ================= AĞ & PİNG =================
        list.Add(new RegistryTweak(
            "net-throttling",
            "Ağ Kısıtlamasını Kaldır (NetworkThrottlingIndex)",
            "Multimedya oynatılırken Windows'un ağ paketlerini saniyede 10'la kısıtlamasını kaldırır.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", RegistryValueKind.DWord, unchecked((int)0xFFFFFFFF))
            }));

        list.Add(BuildNagleTweak());

        list.Add(new RegistryTweak(
            "net-psched",
            "QoS Bant Genişliği Rezervasyonunu Sıfırla",
            "Windows'un sistem güncellemeleri için ayırabileceği varsayılan QoS sınırını sıfırlar.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit", RegistryValueKind.DWord, 0)
            }));

        list.Add(BuildNetshTcpTweak());
        list.Add(BuildAdapterPowerManagementTweak());
        list.Add(BuildInterruptModerationTweak());
        list.Add(BuildEthernetEeeOffTweak());
        list.Add(BuildEthernetFlowControlOffTweak());
        list.Add(BuildQosGamingTweak());

        // ================= GPU =================
        list.Add(new RegistryTweak(
            "gpu-tdr-delay",
            "GPU TDR Zaman Aşımını Artır (Geliştirici)",
            "Ağır shader derlemesi veya Unreal/Unity editör yükünde sürücü sıfırlanmasını (TdrDelay=10s) önler.",
            TweakCategory.Gpu,
            TweakRisk.Guvenli,
            true,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", RegistryValueKind.DWord, 10)
            }));

        list.Add(new RegistryTweak(
            "gpu-mpo-off",
            "MPO (Multi-Plane Overlay) Devre Dışı Bırak",
            "Bazı ekran kartlarında oyun ve tarayıcı geçişlerindeki titreme/takılmayı (stutter) giderir.",
            TweakCategory.Gpu,
            TweakRisk.Gelismis,
            true,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", RegistryValueKind.DWord, 5)
            },
            warningNote: "Yalnızca ekran titremesi veya takılma yaşıyorsanız uygulayın."));

        list.Add(new ServiceTweak(
            "gpu-nv-telemetry",
            "NVIDIA Telemetri Hizmetini Kapat",
            "NVIDIA'nın arka plan telemetri toplama hizmetini (NvTelemetryContainer) devre dışı bırakır.",
            TweakCategory.Gpu,
            TweakRisk.Guvenli,
            "NvTelemetryContainer",
            desiredStartMode: 4,
            defaultRevertStartMode: 2,
            applicable: p => p.HasNvidiaGpu));

        list.Add(BuildGpuMsiModeTweak());

        // ================= GELİŞTİRİCİ (OYUN GELİŞTİRİCİ) =================
        list.Add(new RegistryTweak(
            "dev-mode",
            "Windows Geliştirici Modu",
            "Symlink oluşturma ve geliştirici araçları için Windows Geliştirici Modunu açar.",
            TweakCategory.Dev,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowDevelopmentWithoutDevLicense", RegistryValueKind.DWord, 1)
            }));

        list.Add(new RegistryTweak(
            "dev-long-paths",
            "Uzun Dosya Yollarını Etkinleştir (260+ Karakter)",
            "Unreal Engine, Unity ve C++ derlemelerinde uzun yol hatalarını önler.",
            TweakCategory.Dev,
            TweakRisk.Guvenli,
            false,
            new[]
            {
                new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", RegistryValueKind.DWord, 1)
            }));

        list.Add(BuildDefenderExclusionsTweak());

        return list;
    }

    private static CommandTweak BuildPowerPlanTweak()
    {
        return new CommandTweak(
            "pc-power-plan",
            "Nihai / Yüksek Performans Güç Planı",
            "İşlemci frekansını oyuna ve derlemeye hazır tutmak için Nihai (veya Yüksek) Performans planını etkinleştirir.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var (guid, name) = Services.SystemProfiler.ReadActivePowerPlan();
                if (string.IsNullOrEmpty(guid)) return TweakState.Unknown;
                if (guid.Equals(HighPerfGuid, StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Nihai", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("High performance", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Yüksek performans", StringComparison.OrdinalIgnoreCase))
                    return TweakState.Applied;
                return TweakState.NotApplied;
            },
            apply: () =>
            {
                var (origGuid, _) = Services.SystemProfiler.ReadActivePowerPlan();
                if (!string.IsNullOrEmpty(origGuid))
                    BackupStore.EnsureCustomBackup("power-plan", origGuid, "pc-power-plan", "Önceki Güç Planı");

                var listRes = ProcessRunner.RunSync("powercfg", "/list", 8000);
                string? targetGuid = null;

                // Look for existing Ultimate Performance plan
                foreach (var line in listRes.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) || line.Contains("Nihai", StringComparison.OrdinalIgnoreCase))
                    {
                        var m = Regex.Match(line, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                        if (m.Success) { targetGuid = m.Value; break; }
                    }
                }

                if (targetGuid == null)
                {
                    var dup = ProcessRunner.RunSync("powercfg", $"-duplicatescheme {UltimatePlanTemplateGuid}", 8000);
                    var m = Regex.Match(dup.StdOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    if (dup.ExitCode == 0 && m.Success)
                    {
                        targetGuid = m.Value;
                    }
                }

                if (targetGuid != null)
                {
                    var act = ProcessRunner.RunSync("powercfg", $"-setactive {targetGuid}", 8000);
                    if (act.ExitCode == 0) return;
                }

                // Fallback to High Performance
                var hp = ProcessRunner.RunSync("powercfg", $"-setactive {HighPerfGuid}", 8000);
                if (hp.ExitCode != 0)
                {
                    var dupHp = ProcessRunner.RunSync("powercfg", $"-duplicatescheme {HighPerfGuid}", 8000);
                    var mHp = Regex.Match(dupHp.StdOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    var hpGuid = mHp.Success ? mHp.Value : HighPerfGuid;
                    ProcessRunner.RunSync("powercfg", $"-setactive {hpGuid}", 8000);
                }
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("power-plan");
                if (!string.IsNullOrEmpty(orig))
                    ProcessRunner.RunSync("powercfg", $"-setactive {orig}", 8000);
                else
                    ProcessRunner.RunSync("powercfg", "-setactive 381b4222-f694-41f0-9685-ff5bb260df2e", 8000); // Balanced
            },
            warningNote: "Dizüstü bilgisayarlarda pil ömrünü azaltabilir (prize takılıyken önerilir).");
    }

    private static CommandTweak BuildCoreParkingTweak()
    {
        const string subProc = "54533251-82be-4824-96c1-47b60b740d00";
        const string cpMinCores = "0cc5b647-c1df-4637-891a-dec35c318583";

        return new CommandTweak(
            "pc-core-parking",
            "CPU Çekirdek Park Etmeyi (Core Parking) Kapat",
            "AC güçte tüm işlemci çekirdeklerini aktif tutarak oyun içi anlık takılmaları azaltır.",
            TweakCategory.Pc,
            TweakRisk.Orta,
            false,
            getState: () =>
            {
                var (activeGuid, _) = Services.SystemProfiler.ReadActivePowerPlan();
                if (!string.IsNullOrEmpty(activeGuid))
                {
                    var key = $@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\{activeGuid}\{subProc}\{cpMinCores}";
                    var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, key, "ACSettingIndex");
                    if (val != null)
                        return Convert.ToInt32(val, CultureInfo.InvariantCulture) >= 100 ? TweakState.Applied : TweakState.NotApplied;
                }
                return BackupStore.HasBackupForTweak("pc-core-parking") ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("core-parking", "saved", "pc-core-parking", "Core Parking Önceki Durum");
                ProcessRunner.RunSync("powercfg", $"-attributes {subProc} {cpMinCores} -ATTRIB_HIDE", 6000);
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subProc} {cpMinCores} 100", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("core-parking");
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subProc} {cpMinCores} 10", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            });
    }

    private static CommandTweak BuildNagleTweak()
    {
        const string interfacesRoot = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

        static List<string> GetActiveInterfaceSubKeys()
        {
            var keys = new List<string>();
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var root = hklm.OpenSubKey(interfacesRoot, false);
                if (root == null) return keys;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub, false);
                    if (k == null) continue;
                    var dhcpIp = k.GetValue("DhcpIPAddress")?.ToString() ?? "";
                    var staticIp = k.GetValue("IPAddress") is string[] arr ? string.Join("", arr) : k.GetValue("IPAddress")?.ToString() ?? "";
                    if ((!string.IsNullOrWhiteSpace(dhcpIp) && dhcpIp != "0.0.0.0")
                        || (!string.IsNullOrWhiteSpace(staticIp) && staticIp != "0.0.0.0"))
                    {
                        keys.Add($@"{interfacesRoot}\{sub}");
                    }
                }
            }
            catch { }
            return keys;
        }

        return new CommandTweak(
            "net-nagle",
            "Nagle Algoritmasını Kapat (TcpAckFrequency / TCPNoDelay)",
            "Küçük oyun paketlerinin biriktirilmeden anında gönderilmesini sağlayarak gecikmeyi düşürür.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var keys = GetActiveInterfaceSubKeys();
                if (keys.Count == 0) return TweakState.Unknown;
                foreach (var k in keys)
                {
                    var ack = RegistryHelper.ReadValue(RegistryHive.LocalMachine, k, "TcpAckFrequency");
                    var nd = RegistryHelper.ReadValue(RegistryHive.LocalMachine, k, "TCPNoDelay");
                    if (!RegistryHelper.ValuesMatch(ack, 1, RegistryValueKind.DWord)
                        || !RegistryHelper.ValuesMatch(nd, 1, RegistryValueKind.DWord))
                        return TweakState.NotApplied;
                }
                return TweakState.Applied;
            },
            apply: () =>
            {
                var keys = GetActiveInterfaceSubKeys();
                foreach (var k in keys)
                {
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, k, "TcpAckFrequency", "net-nagle", "Nagle TcpAckFrequency");
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, k, "TCPNoDelay", "net-nagle", "Nagle TCPNoDelay");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, k, "TcpAckFrequency", RegistryValueKind.DWord, 1);
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, k, "TCPNoDelay", RegistryValueKind.DWord, 1);
                }
            },
            revert: () =>
            {
                foreach (var k in GetActiveInterfaceSubKeys())
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, k, "TcpAckFrequency");
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, k, "TCPNoDelay");
                }
            });
    }

    private static string? FindActiveNicClassSubKey()
    {
        try
        {
            var guid = Services.SystemProfiler.ReadActiveAdapter()?.InterfaceGuid;
            if (string.IsNullOrEmpty(guid)) return null;
            const string classRoot = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var root = hklm.OpenSubKey(classRoot, false);
            if (root == null) return null;
            foreach (var sub in root.GetSubKeyNames())
            {
                if (!sub.StartsWith("0", StringComparison.Ordinal)) continue;
                using var k = root.OpenSubKey(sub, false);
                var netCfgId = k?.GetValue("NetCfgInstanceId")?.ToString();
                if (string.Equals(netCfgId, guid, StringComparison.OrdinalIgnoreCase))
                    return $@"{classRoot}\{sub}";
            }
        }
        catch { }
        return null;
    }

    private static CommandTweak BuildNetshTcpTweak()
    {
        return new CommandTweak(
            "net-tcp-global",
            "TCP Genel Ayarlarını Optimize Et (AutoTuning / RSS / CTCP)",
            "TCP pencere ölçekleme (normal), RSS ve düşük gecikmeli tıkanıklık denetimini ayarlar.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                try
                {
                    var scope = new ManagementScope(@"\\.\root\StandardCimv2");
                    scope.Connect();
                    using var searcher = new ManagementObjectSearcher(scope,
                        new ObjectQuery("SELECT AutoTuningLevelLocal FROM MSFT_NetTCPSetting WHERE SettingName='Internet'"));
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var v = obj["AutoTuningLevelLocal"]?.ToString() ?? "";
                        return (v == "3" || v.Equals("Normal", StringComparison.OrdinalIgnoreCase))
                            ? TweakState.Applied
                            : TweakState.NotApplied;
                    }
                    return TweakState.Unknown;
                }
                catch
                {
                    return TweakState.Unknown;
                }
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("net-tcp-global", "applied", "net-tcp-global", "TCP Genel Ayarları");
                TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global rss=enabled");
                TryNetsh("int tcp set global timestamps=disabled");
                TryNetsh("int tcp set global initialRto=2000");
                TryNetsh("int tcp set supplemental internet congestionprovider=ctcp");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-tcp-global");
                TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global initialRto=3000");
                TryNetsh("int tcp set supplemental internet congestionprovider=default");
            });

        static void TryNetsh(string args)
        {
            try
            {
                var r = ProcessRunner.RunSync("netsh", args, 8000);
                if (r.ExitCode != 0)
                    AppLogger.Warn($"netsh komutu atlandı ({args}): {r.StdOut.Trim()} {r.StdErr.Trim()}");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"netsh hatası ({args}): {ex.Message}");
            }
        }
    }

    private static CommandTweak BuildAdapterPowerManagementTweak()
    {
        return new CommandTweak(
            "net-adapter-power",
            "Ağ Bağdaştırıcısı Güç Tasarrufunu Kapat",
            "Windows'un Ethernet/Wi-Fi kartını uyku moduna alarak ping dalgalanması yaratmasını önler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "PnPCapabilities");
                if (val == null) return TweakState.NotApplied;
                var flags = Convert.ToInt32(val, CultureInfo.InvariantCulture);
                return (flags & 0x18) != 0 ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey != null)
                {
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, "PnPCapabilities", "net-adapter-power", "Ağ Kartı PnPCapabilities");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, "PnPCapabilities", RegistryValueKind.DWord, 24);
                }
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (!string.IsNullOrEmpty(adapterName))
                {
                    var escaped = adapterName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Disable-NetAdapterPowerManagement -Name '{escaped}' -NoRestart -ErrorAction SilentlyContinue");
                }
                BackupStore.EnsureCustomBackup("net-adapter-power", "Enabled", "net-adapter-power", "Ağ Kartı Güç Tasarrufu");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-adapter-power");
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey != null)
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, "PnPCapabilities");
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (!string.IsNullOrEmpty(adapterName))
                {
                    var escaped = adapterName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Enable-NetAdapterPowerManagement -Name '{escaped}' -NoRestart -ErrorAction SilentlyContinue");
                }
            });
    }

    private static CommandTweak BuildInterruptModerationTweak()
    {
        return new CommandTweak(
            "net-interrupt-mod",
            "Ethernet Kesme Denetimini (Interrupt Moderation) Kapat",
            "Kablolu bağlantıda paketlerin bekletilmeden işlenmesini sağlar (CPU yükünü hafif artırabilir).",
            TweakCategory.Network,
            TweakRisk.Gelismis,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            warningNote: "Yalnızca kablolu Ethernet kartları için önerilir; CPU kesme sayısını artırır.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "*InterruptModeration")?.ToString()?.Trim();
                if (v == "0") return TweakState.Applied;
                if (v == "1") return TweakState.NotApplied;
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var cur = ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Get-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty RegistryValue",
                    8000).StdOut.Trim();
                BackupStore.EnsureCustomBackup("net-interrupt-mod", string.IsNullOrEmpty(cur) ? "1" : cur, "net-interrupt-mod", "Interrupt Moderation");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -RegistryValue 0 -ErrorAction SilentlyContinue");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-interrupt-mod") ?? "1";
                ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapter -Physical | Where-Object {{$_.Status -eq 'Up' -and $_.MediaType -match '802.3'}} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -RegistryValue {orig} -ErrorAction SilentlyContinue");
            });
    }

    private static CommandTweak BuildDefenderExclusionsTweak()
    {
        string[] devProcesses =
        {
            "devenv.exe", "MSBuild.exe", "UnrealEditor.exe", "Unity.exe",
            "cl.exe", "link.exe", "ShaderCompileWorker.exe"
        };

        return new CommandTweak(
            "dev-defender-exclusions",
            "Geliştirici Araçları & Proje Klasörü Defender Dışlaması",
            "Visual Studio, Unity, Unreal ve seçili proje klasörlerini gerçek zamanlı tarama dışı bırakarak derlemeyi hızlandırır.",
            TweakCategory.Dev,
            TweakRisk.Gelismis,
            false,
            warningNote: "Seçilen klasörler ve derleyici işlemleri Defender taramasından muaf tutulur (korumayı azaltır).",
            getState: () =>
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Processes", false);
                    if (key == null) return TweakState.Unknown;
                    return key.GetValueNames().Any(n => n.Equals("devenv.exe", StringComparison.OrdinalIgnoreCase))
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                var settings = SettingsStore.Load();
                var procList = string.Join(",", devProcesses.Select(p => $"'{p}'"));
                ProcessRunner.RunPowerShellSync($"Add-MpPreference -ExclusionProcess {procList}");
                foreach (var folder in settings.DefenderExclusionFolders)
                {
                    if (Directory.Exists(folder))
                    {
                        var escaped = folder.Replace("'", "''");
                        ProcessRunner.RunPowerShellSync($"Add-MpPreference -ExclusionPath '{escaped}'");
                    }
                }
                BackupStore.EnsureCustomBackup("dev-defender-exclusions", "applied", "dev-defender-exclusions", "Defender Geliştirici Dışlamaları");
            },
            revert: () =>
            {
                var settings = SettingsStore.Load();
                var procList = string.Join(",", devProcesses.Select(p => $"'{p}'"));
                ProcessRunner.RunPowerShellSync($"Remove-MpPreference -ExclusionProcess {procList} -ErrorAction SilentlyContinue");
                foreach (var folder in settings.DefenderExclusionFolders)
                {
                    var escaped = folder.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Remove-MpPreference -ExclusionPath '{escaped}' -ErrorAction SilentlyContinue");
                }
                BackupStore.PopCustomBackup("dev-defender-exclusions");
            });
    }

    private static CommandTweak BuildWindowedGameOptTweak()
    {
        const string regPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string valueName = "DirectXUserGlobalSettings";
        const string flag = "SwapEffectUpgradeEnable=1;";

        return new CommandTweak(
            "pc-windowed-opt",
            "Windows 11 Pencereli Oyun Optimizasyonu",
            "Pencereli ve kenarlıksız (Borderless) DX10/DX11 oyunlarda gecikmeyi düşürüp Auto HDR/VRR uyumluluğunu artırır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var val = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                return val.Contains("SwapEffectUpgradeEnable=1", StringComparison.OrdinalIgnoreCase)
                    ? TweakState.Applied
                    : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, regPath, valueName, "pc-windowed-opt", "Pencereli Oyun Optimizasyonu");
                var current = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                if (!current.Contains("SwapEffectUpgradeEnable=1", StringComparison.OrdinalIgnoreCase))
                {
                    var updated = current.Replace("SwapEffectUpgradeEnable=0;", "", StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(updated) && !updated.EndsWith(';')) updated += ";";
                    updated += flag;
                    RegistryHelper.WriteValue(RegistryHive.CurrentUser, regPath, valueName, RegistryValueKind.String, updated);
                }
            },
            revert: () =>
            {
                BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, regPath, valueName);
            });
    }

    private static CommandTweak BuildPowerSettingAcZeroTweak(
        string id,
        string title,
        string description,
        TweakRisk risk,
        string subGroupGuid,
        string settingGuid,
        int defaultRevertAcValue)
    {
        return new CommandTweak(
            id,
            title,
            description,
            TweakCategory.Pc,
            risk,
            false,
            getState: () =>
            {
                var res = ProcessRunner.RunSync("powercfg", $"/query scheme_current {subGroupGuid} {settingGuid}", 6000);
                if (res.ExitCode != 0) return TweakState.Unknown;
                var matches = Regex.Matches(res.StdOut, @"0x([0-9a-fA-F]{8})");
                if (matches.Count >= 2)
                {
                    var acVal = Convert.ToInt32(matches[^2].Groups[1].Value, 16);
                    return acVal == 0 ? TweakState.Applied : TweakState.NotApplied;
                }
                return TweakState.Unknown;
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup(id, defaultRevertAcValue.ToString(CultureInfo.InvariantCulture), id, title);
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subGroupGuid} {settingGuid} 0", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup(id) ?? defaultRevertAcValue.ToString(CultureInfo.InvariantCulture);
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subGroupGuid} {settingGuid} {orig}", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            });
    }

    private static CommandTweak BuildHibernationOffTweak()
    {
        return new CommandTweak(
            "pc-hibernation-off",
            "Hazırda Bekletmeyi (Hibernation) Kapat",
            "C:\\hiberfil.sys dosyasını kaldırarak SSD'de 8-16 GB boş yer açar (Fast Startup kapanır).",
            TweakCategory.Pc,
            TweakRisk.Gelismis,
            false,
            warningNote: "Dizüstü bilgisayarlarda Hazırda Bekletme ve Hızlı Başlatma (Fast Startup) devre dışı kalır.",
            getState: () =>
            {
                try
                {
                    return Services.SystemHealthService.ReadHibernationEnabled()
                        ? TweakState.NotApplied
                        : TweakState.Applied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("pc-hibernation-off", "on", "pc-hibernation-off", "Hazırda Bekletme");
                ProcessRunner.RunSync("powercfg", "/hibernate off", 10000);
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("pc-hibernation-off");
                ProcessRunner.RunSync("powercfg", "/hibernate on", 10000);
            });
    }

    private static CommandTweak BuildEthernetEeeOffTweak()
    {
        string[] eeeKeywords = { "*EEE", "EEE", "GreenEthernet", "PowerSavingMode" };

        return new CommandTweak(
            "net-eee-off",
            "Ethernet Enerji Tasarrufunu (EEE / Green Ethernet) Kapat",
            "Kablolu ağ kartının düşük trafikte enerji tasarrufu moduna geçip ani ping yükseltmesini önler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                bool foundAny = false;
                foreach (var kw in eeeKeywords)
                {
                    var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    foundAny = true;
                    if (v != "0") return TweakState.NotApplied;
                }
                return foundAny ? TweakState.Applied : TweakState.Unknown;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                if (nicKey != null)
                {
                    foreach (var kw in eeeKeywords)
                    {
                        var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString();
                        if (cur == null) continue;
                        BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, kw, "net-eee-off", $"Ethernet {kw}");
                        RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, kw, RegistryValueKind.String, "0");
                        if (!string.IsNullOrEmpty(escapedAdapter))
                        {
                            ProcessRunner.RunPowerShellSync(
                                $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue");
                        }
                    }
                }
            },
            revert: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                if (nicKey != null)
                {
                    foreach (var kw in eeeKeywords)
                    {
                        BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, kw);
                        var restored = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(restored) && !string.IsNullOrEmpty(escapedAdapter))
                        {
                            ProcessRunner.RunPowerShellSync(
                                $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue '{restored}' -NoRestart -ErrorAction SilentlyContinue");
                        }
                    }
                }
            });
    }

    private static CommandTweak BuildEthernetFlowControlOffTweak()
    {
        return new CommandTweak(
            "net-flow-control-off",
            "Ethernet Akış Denetimini (Flow Control) Kapat",
            "Ağ kartının paket bekletme (pause frame) mekanizmasını kapatarak gecikmeyi en aza indirir.",
            TweakCategory.Network,
            TweakRisk.Gelismis,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            warningNote: "Yalnızca kablolu Ethernet kartları için önerilir.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "*FlowControl")?.ToString()?.Trim();
                if (v == "0") return TweakState.Applied;
                if (!string.IsNullOrEmpty(v)) return TweakState.NotApplied;
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var cur = ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Get-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty RegistryValue",
                    8000).StdOut.Trim();
                BackupStore.EnsureCustomBackup("net-flow-control-off", string.IsNullOrEmpty(cur) ? "3" : cur, "net-flow-control-off", "Ethernet Flow Control");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -RegistryValue 0 -ErrorAction SilentlyContinue");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-flow-control-off") ?? "3";
                ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapter -Physical | Where-Object {{$_.Status -eq 'Up' -and $_.MediaType -match '802.3'}} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -RegistryValue {orig} -ErrorAction SilentlyContinue");
            });
    }

    private static CommandTweak BuildNtfsPerfTweak()
    {
        const string fsKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";
        return new CommandTweak(
            "pc-ntfs-perf",
            "NTFS Dosya Erişim Optimizasyonu (LastAccess & 8.3)",
            "Gereksiz son erişim zaman damgası ve kısa dosya adı üretimini kapatarak Unreal/Unity/VS derlemelerini hızlandırır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var la = RegistryHelper.ReadValue(RegistryHive.LocalMachine, fsKey, "NtfsDisableLastAccessUpdate");
                var s83 = RegistryHelper.ReadValue(RegistryHive.LocalMachine, fsKey, "NtfsDisable8dot3NameCreation");
                if (la == null || s83 == null) return TweakState.Unknown;
                var laDisabled = (Convert.ToInt32(la, CultureInfo.InvariantCulture) & 1) == 1;
                var s83Disabled = Convert.ToInt32(s83, CultureInfo.InvariantCulture) == 1;
                return (laDisabled && s83Disabled) ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, fsKey, "NtfsDisableLastAccessUpdate", "pc-ntfs-perf", "NTFS LastAccess");
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, fsKey, "NtfsDisable8dot3NameCreation", "pc-ntfs-perf", "NTFS 8dot3");
                ProcessRunner.RunSync("fsutil", "behavior set disablelastaccess 1", 8000);
                ProcessRunner.RunSync("fsutil", "behavior set disable8dot3 1", 8000);
            },
            revert: () =>
            {
                BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, fsKey, "NtfsDisableLastAccessUpdate");
                BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, fsKey, "NtfsDisable8dot3NameCreation");
            });
    }

    private static CommandTweak BuildTelemetryScheduledTasksTweak()
    {
        string[] taskPaths =
        {
            @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
            @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
            @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
            @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
            @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector"
        };

        return new CommandTweak(
            "priv-sched-tasks",
            "Telemetri Zamanlanmış Görevlerini Kapat",
            "Oyun veya derleme sırasında rastgele CPU/disk sıçraması yapan Microsoft telemetri zamanlı görevlerini durdurur.",
            TweakCategory.Privacy,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                try
                {
                    var schedType = Type.GetTypeFromProgID("Schedule.Service");
                    if (schedType == null) return TweakState.Unknown;
                    dynamic svc = Activator.CreateInstance(schedType)!;
                    svc.Connect();
                    var folder = svc.GetFolder(@"\Microsoft\Windows\Application Experience");
                    var task = folder.GetTask("Microsoft Compatibility Appraiser");
                    return (bool)task.Enabled ? TweakState.NotApplied : TweakState.Applied;
                }
                catch
                {
                    return BackupStore.HasBackupForTweak("priv-sched-tasks") ? TweakState.Applied : TweakState.Unknown;
                }
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("priv-sched-tasks", "enabled", "priv-sched-tasks", "Telemetri Zamanlı Görevleri");
                foreach (var tn in taskPaths)
                    ProcessRunner.RunSync("schtasks", $"/Change /TN \"{tn}\" /DISABLE", 8000);
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("priv-sched-tasks");
                foreach (var tn in taskPaths)
                    ProcessRunner.RunSync("schtasks", $"/Change /TN \"{tn}\" /ENABLE", 8000);
            });
    }

    private static CommandTweak BuildGpuMsiModeTweak()
    {
        static string? FindDiscreteGpuPnpId()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
                string? fallbackPci = null;
                foreach (ManagementObject obj in searcher.Get())
                {
                    var pnp = obj["PNPDeviceID"]?.ToString() ?? "";
                    var name = obj["Name"]?.ToString() ?? "";
                    if (!pnp.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) continue;
                    fallbackPci ??= pnp;
                    if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Arc", StringComparison.OrdinalIgnoreCase))
                    {
                        return pnp;
                    }
                }
                return fallbackPci;
            }
            catch { return null; }
        }

        string? cachedPnp = null;
        bool pnpChecked = false;
        string? GetMsiSubKey()
        {
            if (!pnpChecked)
            {
                cachedPnp = FindDiscreteGpuPnpId();
                pnpChecked = true;
            }
            return string.IsNullOrEmpty(cachedPnp)
                ? null
                : $@"SYSTEM\CurrentControlSet\Enum\{cachedPnp}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
        }

        return new CommandTweak(
            "gpu-msi-mode",
            "GPU MSI Mode (Düşük Kesme Gecikmesi)",
            "Ekran kartı sürücü kesmelerini MSI moduna geçirerek DPC gecikmesini azaltır.",
            TweakCategory.Gpu,
            TweakRisk.Gelismis,
            true,
            applicable: p => p.Gpus.Any(g => g.PnpDeviceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)),
            warningNote: "Modern RTX/RX GPU'larda genellikle açıktır; yeniden başlatma gerektirir.",
            getState: () =>
            {
                var subKey = GetMsiSubKey();
                if (subKey == null) return TweakState.Unknown;
                var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, subKey, "MSISupported");
                if (val == null) return TweakState.NotApplied;
                return Convert.ToInt32(val, CultureInfo.InvariantCulture) == 1 ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                var subKey = GetMsiSubKey() ?? throw new InvalidOperationException("PCI ekran kartı bulunamadı.");
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, subKey, "MSISupported", "gpu-msi-mode", "GPU MSI Mode");
                RegistryHelper.WriteValue(RegistryHive.LocalMachine, subKey, "MSISupported", RegistryValueKind.DWord, 1);
            },
            revert: () =>
            {
                var subKey = GetMsiSubKey();
                if (subKey != null)
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, subKey, "MSISupported");
            });
    }

    private static CommandTweak BuildQosGamingTweak()
    {
        const string qosRegPath = @"SOFTWARE\Policies\Microsoft\Windows\QoS";
        return new CommandTweak(
            "net-qos-gaming",
            "Oyunlarım İçin QoS Paket Önceliği (DSCP 46)",
            "Oyunlarım listesindeki oyunların ağ paketlerini ağda yüksek öncelikle (DSCP 46) işaretler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            getState: () =>
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = hklm.OpenSubKey(qosRegPath, false);
                    if (key == null) return TweakState.NotApplied;
                    return key.GetSubKeyNames().Any(n => n.StartsWith("OptiCore_QoS_", StringComparison.OrdinalIgnoreCase))
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                var games = SettingsStore.Load().MyGameExes;
                if (games.Count == 0)
                    throw new InvalidOperationException("Önce 'GPU & Oyunlar → Oyunlarım' listesine en az bir oyun .exe dosyası ekleyin.");

                foreach (var game in games)
                {
                    var exeName = Path.GetFileName(game);
                    var policyName = $"OptiCore_QoS_{Path.GetFileNameWithoutExtension(game)}";
                    var escaped = exeName.Replace("'", "''");
                    var escapedPol = policyName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync(
                        $"Remove-NetQosPolicy -Name '{escapedPol}' -Confirm:$false -ErrorAction SilentlyContinue; " +
                        $"New-NetQosPolicy -Name '{escapedPol}' -AppPathNameMatchCondition '{escaped}' -DSCPAction 46 -NetworkProfile All -ErrorAction Stop | Out-Null");
                }
                BackupStore.EnsureCustomBackup("net-qos-gaming", "applied", "net-qos-gaming", "Oyun QoS DSCP 46");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-qos-gaming");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object {$_.Name -like 'OptiCore_QoS_*'} | Remove-NetQosPolicy -Confirm:$false -ErrorAction SilentlyContinue");
            });
    }
}
