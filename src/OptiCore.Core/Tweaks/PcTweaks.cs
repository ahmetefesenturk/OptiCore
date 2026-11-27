using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

internal static class PcTweaks
{
    internal static IEnumerable<ITweak> Build()
    {
        var list = new List<ITweak>
        {
            BuildPowerPlanTweak(),
            BuildCoreParkingTweak(),

            new RegistryTweak(
                "pc-gamemode",
                "Windows Oyun Modu",
                "Oyun çalışırken arka plan görevlerini azaltıp CPU/GPU önceliğini oyuna verir.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", RegistryValueKind.DWord, 1)
                }),

            new RegistryTweak(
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
                }),

            new RegistryTweak(
                "pc-hags",
                "Donanım Hızlandırmalı GPU Zamanlaması (HAGS)",
                "GPU bellek yönetimini ekran kartına devrederek gecikmeyi azaltır.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                true,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", RegistryValueKind.DWord, 2)
                }),

            new RegistryTweak(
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
                }),

            new RegistryTweak(
                "pc-win32priority",
                "İşlemci Öncelik Ayrımı (Win32PrioritySeparation = 0x26)",
                "Ön plandaki oyun ve aktif pencereye kısa, hızlı CPU zaman dilimleri ayırır.",
                TweakCategory.Pc,
                TweakRisk.Orta,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", RegistryValueKind.DWord, 0x26)
                }),

            new RegistryTweak(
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
                }),

            new RegistryTweak(
                "pc-bg-apps",
                "Arka Plan UWP Uygulamalarını Kapat",
                "Mağaza uygulamalarının arka planda çalışmasını kapatır (Windows 11 Ekran Alıntısı Aracını etkileyebilir).",
                TweakCategory.Pc,
                TweakRisk.Orta,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", RegistryValueKind.DWord, 1)
                },
                warningNote: "Windows 11 Ekran Alıntısı Aracı (Snipping Tool) ilk denemede ekran görüntüsü almayabilir; yaşarsanız bu ayarı kapatın."),

            new RegistryTweak(
                "pc-startup-delay",
                "Başlangıç Uygulaması Gecikmesini Kaldır",
                "Oturum açılışında Windows'un başlangıç programlarını bekletme süresini sıfırlar.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", RegistryValueKind.DWord, 0)
                }),

            new ServiceTweak(
                "pc-sysmain",
                "SysMain (Superfetch) Hizmetini Kapat (SSD)",
                "SSD disklerde gereksiz arka plan önbellekleme disk ve RAM kullanımını azaltır.",
                TweakCategory.Pc,
                TweakRisk.Orta,
                "SysMain",
                desiredStartMode: 4,
                defaultRevertStartMode: 2,
                applicable: p => p.SystemDriveIsSsd),

            new ServiceTweak(
                "pc-wsearch",
                "Windows Arama Dizinlemeyi (WSearch) Kapat",
                "Sürekli dosya tarayan Windows Search hizmetini kapatır (Başlat araması yavaşlayabilir).",
                TweakCategory.Pc,
                TweakRisk.Gelismis,
                "WSearch",
                desiredStartMode: 4,
                defaultRevertStartMode: 2,
                warningNote: "Dosya ve Başlat aramaları yavaşlayabilir."),

            new RegistryTweak(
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
                warningNote: "Bazı oyunlarda Alt+Tab geçişi yavaşlayabilir."),

            BuildWindowedGameOptTweak(),

            BuildPowerSettingAcZeroTweak(
                id: "pc-usb-suspend",
                title: "USB Seçici Askıya Almayı Kapat (Prizde)",
                description: "Oyun faresi, klavye ve kulaklık USB portlarının güç tasarrufu için uyutulmasını önler.",
                risk: TweakRisk.Guvenli,
                subGroupGuid: "2a737441-1930-4402-8d77-b2bebba308a3",
                settingGuid: "48e6b7a6-50f5-4782-a5d4-53bb8f07e226",
                defaultRevertAcValue: 1),

            BuildPowerSettingAcZeroTweak(
                id: "pc-pcie-aspm",
                title: "PCIe Güç Tasarrufunu (ASPM) Kapat (Prizde)",
                description: "Ekran kartı ve NVMe SSD PCIe bağlantılarının güç tasarruf moduna girmesini engeller.",
                risk: TweakRisk.Orta,
                subGroupGuid: "501a4d13-42af-4429-9fd1-a8218c268e20",
                settingGuid: "ee12f906-d277-404b-b6da-e5fa1a576df5",
                defaultRevertAcValue: 1),

            BuildPowerSettingAcZeroTweak(
                id: "pc-disk-idle-off",
                title: "Sabit Disk / SSD Boşta Kapanmasını Kapat (Prizde)",
                description: "Prizde çalışırken ikincil SSD/HDD'lerin uykuya geçip oyunlarda anlık donma yaratmasını önler.",
                risk: TweakRisk.Guvenli,
                subGroupGuid: "0012ee47-9041-4b5d-9b77-535fba8b1442",
                settingGuid: "6738e2c4-e8a5-4a42-b16a-e040e769756e",
                defaultRevertAcValue: 1200),

            BuildHibernationOffTweak(),

            new RegistryTweak(
                "pc-timer-global",
                "Global 0.5ms Zamanlayıcı İsteğini Aç (Win 11)",
                "Windows 11'de yüksek hassasiyetli zamanlayıcı isteklerinin sistem genelinde geçerli olmasını sağlar.",
                TweakCategory.Pc,
                TweakRisk.Orta,
                true,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", RegistryValueKind.DWord, 1)
                }),

            new RegistryTweak(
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
                }),

            BuildWidgetsAndSearchOffTweak(),

            BuildNtfsPerfTweak(),

            new RegistryTweak(
                "pc-wu-no-drivers",
                "Windows Update Sürücü Güncellemesini Kapat",
                "Windows Update'in ekran kartı ve donanım sürücülerini otomatik değiştirip bozmasını engeller.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", RegistryValueKind.DWord, 1)
                }),

            new RegistryTweak(
                "pc-delivery-opt-off",
                "Windows Update P2P Paylaşımını Kapat",
                "Teslim İyileştirme P2P yükleme paylaşımını kapatarak oyun sırasında ani ping sıçramalarını önler.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", RegistryValueKind.DWord, 0)
                }),

            new RegistryTweak(
                "pc-power-throttling-off",
                "Windows Güç Kısıtlamasını (Power Throttling) Kapat",
                "İşlemci çekirdeklerinin Windows tarafından otomatik hız kısıtlamasına girmesini engeller.",
                TweakCategory.Pc,
                TweakRisk.Orta,
                true,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", RegistryValueKind.DWord, 1)
                }),

            new RegistryTweak(
                "pc-fast-startup-off",
                "Hızlı Başlatmayı (Fast Startup) Kapat",
                "Kapatıp açarken çekirdeğin temiz başlamasını sağlayarak RAM şişmesi ve sürücü takılmalarını önler.",
                TweakCategory.Pc,
                TweakRisk.Orta,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", RegistryValueKind.DWord, 0)
                }),

            BuildRawMouseTweak(),

            new RegistryTweak(
                "pc-keyboard-fast",
                "Klavye Tepki & Tekrar Hızını Optimize Et",
                "Klavye tekrar gecikmesini en aza indirip (KeyboardDelay=0) tekrar hızını maksimuma (31) çıkarır.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Control Panel\Keyboard", "KeyboardDelay", RegistryValueKind.String, "0"),
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Control Panel\Keyboard", "KeyboardSpeed", RegistryValueKind.String, "31")
                }),

            new RegistryTweak(
                "pc-browser-bg-off",
                "Chrome & Brave Arka Plan Modunu Kapat",
                "Tarayıcı kapalıyken arka planda RAM ve CPU kullanmasını resmi grup ilkesiyle durdurur.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Google\Chrome", "BackgroundModeEnabled", RegistryValueKind.DWord, 0),
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\BraveSoftware\Brave", "BackgroundModeEnabled", RegistryValueKind.DWord, 0)
                }),

            new RegistryTweak(
                "pc-gamebar-off",
                "Xbox Game Bar Arka Plan Tetikleyicilerini Kapat",
                "Oyun açılışlarında AppCapture ve Game Bar otomatik tetikleyicilerini kapatır.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", RegistryValueKind.DWord, 0),
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\GameBar", "UseNexusForGameBarEnabled", RegistryValueKind.DWord, 0),
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\GameBar", "ShowStartupPanel", RegistryValueKind.DWord, 0)
                }),

            new RegistryTweak(
                "pc-audio-ducking-off",
                "Arama / Discord Ses Kısma Otomasyonunu Kapat",
                "Sesli görüşme veya Discord açıkken Windows'un oyun sesini %80 kısmasını engeller.",
                TweakCategory.Pc,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Multimedia\Audio", "UserDuckingPreference", RegistryValueKind.DWord, 3)
                })
        };

        return list;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    private static CommandTweak BuildRawMouseTweak()
    {
        const string mouseKey = @"Control Panel\Mouse";
        const uint spiSetMouse = 0x0004;
        const uint spifSendWinIniChange = 0x03;

        return new CommandTweak(
            "pc-mouse-raw",
            "Fare İvmelenmesini Kapat (1:1 Raw His)",
            "Windows 'İşaretçi hassasiyetini artır' ivmelenmesini kapatarak nişan ve masaüstü hareketlerinde 1:1 tutarlılık sağlar.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var s = RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseSpeed")?.ToString()?.Trim();
                var t1 = RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1")?.ToString()?.Trim();
                var t2 = RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2")?.ToString()?.Trim();
                if (s == null || t1 == null || t2 == null)
                    return TweakState.NotApplied;
                return (s == "0" && t1 == "0" && t2 == "0") ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseSpeed", "pc-mouse-raw", "MouseSpeed");
                BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1", "pc-mouse-raw", "MouseThreshold1");
                BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2", "pc-mouse-raw", "MouseThreshold2");
                RegistryHelper.WriteValue(RegistryHive.CurrentUser, mouseKey, "MouseSpeed", RegistryValueKind.String, "0");
                RegistryHelper.WriteValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1", RegistryValueKind.String, "0");
                RegistryHelper.WriteValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2", RegistryValueKind.String, "0");
                try { SystemParametersInfoW(spiSetMouse, 0, new[] { 0, 0, 0 }, spifSendWinIniChange); } catch { }
            },
            revert: () =>
            {
                BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseSpeed");
                BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1");
                BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2");
                int s = int.TryParse(RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseSpeed")?.ToString(), out var sv) ? sv : 1;
                int t1 = int.TryParse(RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1")?.ToString(), out var tv1) ? tv1 : 6;
                int t2 = int.TryParse(RegistryHelper.ReadValue(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2")?.ToString(), out var tv2) ? tv2 : 10;
                try { SystemParametersInfoW(spiSetMouse, 0, new[] { t1, t2, s }, spifSendWinIniChange); } catch { }
            });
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
                if (guid.Equals(TweakCatalog.HighPerfGuid, StringComparison.OrdinalIgnoreCase)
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
                    var dup = ProcessRunner.RunSync("powercfg", $"-duplicatescheme {TweakCatalog.UltimatePlanTemplateGuid}", 8000);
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

                var hp = ProcessRunner.RunSync("powercfg", $"-setactive {TweakCatalog.HighPerfGuid}", 8000);
                if (hp.ExitCode != 0)
                {
                    var dupHp = ProcessRunner.RunSync("powercfg", $"-duplicatescheme {TweakCatalog.HighPerfGuid}", 8000);
                    var mHp = Regex.Match(dupHp.StdOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    var hpGuid = mHp.Success ? mHp.Value : TweakCatalog.HighPerfGuid;
                    ProcessRunner.RunSync("powercfg", $"-setactive {hpGuid}", 8000);
                }
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("power-plan");
                if (!string.IsNullOrEmpty(orig))
                    ProcessRunner.RunSync("powercfg", $"-setactive {orig}", 8000);
                else
                    ProcessRunner.RunSync("powercfg", "-setactive 381b4222-f694-41f0-9685-ff5bb260df2e", 8000);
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
                var current = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                if (current.Contains("VRROptimizeEnable=1", StringComparison.OrdinalIgnoreCase))
                {
                    var cleaned = current.Replace("SwapEffectUpgradeEnable=1;", "", StringComparison.OrdinalIgnoreCase)
                                         .Replace("SwapEffectUpgradeEnable=1", "", StringComparison.OrdinalIgnoreCase);
                    RegistryHelper.WriteValue(RegistryHive.CurrentUser, regPath, valueName, RegistryValueKind.String, cleaned);
                    foreach (var row in BackupStore.GetBackupsForTweak("pc-windowed-opt"))
                        BackupStore.RemoveBackupRow(row);
                }
                else
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, regPath, valueName);
                }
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
                string orig = defaultRevertAcValue.ToString(CultureInfo.InvariantCulture);
                try
                {
                    var q = ProcessRunner.RunSync("powercfg", $"/query scheme_current {subGroupGuid} {settingGuid}", 6000);
                    if (q.ExitCode == 0)
                    {
                        var matches = Regex.Matches(q.StdOut, @"0x([0-9a-fA-F]{8})");
                        if (matches.Count >= 2)
                            orig = Convert.ToInt32(matches[^2].Groups[1].Value, 16).ToString(CultureInfo.InvariantCulture);
                    }
                }
                catch { }

                BackupStore.EnsureCustomBackup(id, orig, id, title);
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

    private static CommandTweak BuildWidgetsAndSearchOffTweak()
    {
        const string explorerPol = @"SOFTWARE\Policies\Microsoft\Windows\Explorer";
        const string dshPol = @"SOFTWARE\Policies\Microsoft\Dsh";
        return new CommandTweak(
            "pc-widgets-search-off",
            "Widgets ve Başlat Web Aramasını Kapat",
            "Başlat menüsü web aramasını kapatır ve izin verilen sistemlerde Widgets ilkesini devre dışı bırakır.",
            TweakCategory.Pc,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var web = RegistryHelper.ReadValue(RegistryHive.LocalMachine, explorerPol, "DisableSearchBoxSuggestions");
                return RegistryHelper.ValuesMatch(web, 1, RegistryValueKind.DWord) ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, explorerPol, "DisableSearchBoxSuggestions", "pc-widgets-search-off", "Başlat Web Araması");
                RegistryHelper.WriteValue(RegistryHive.LocalMachine, explorerPol, "DisableSearchBoxSuggestions", RegistryValueKind.DWord, 1);

                // Dsh policy key can be protected by Windows 11 UCPD.sys on some 24H2/25H2 builds; apply best-effort.
                try
                {
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, dshPol, "AllowNewsAndInterests", "pc-widgets-search-off", "Widgets İlkesi");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, dshPol, "AllowNewsAndInterests", RegistryValueKind.DWord, 0);
                }
                catch { }
            },
            revert: () =>
            {
                BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, explorerPol, "DisableSearchBoxSuggestions");
                try { BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, dshPol, "AllowNewsAndInterests"); }
                catch { }
            });
    }
}
