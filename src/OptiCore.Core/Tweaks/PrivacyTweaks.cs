using System;
using System.Collections.Generic;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

internal static class PrivacyTweaks
{
    internal static IEnumerable<ITweak> Build()
    {
        return new ITweak[]
        {
            new ServiceTweak(
                "priv-diagtrack",
                "DiagTrack Telemetri Hizmetini Kapat",
                "Windows kullanım verilerini Microsoft'a gönderen telemetri hizmetini devre dışı bırakır.",
                TweakCategory.Privacy,
                TweakRisk.Guvenli,
                "DiagTrack",
                desiredStartMode: 4,
                defaultRevertStartMode: 2),

            new ServiceTweak(
                "priv-dmwappush",
                "WAP Push Telemetri Yönlendirme Hizmetini Kapat",
                "Telemetri veri toplama yardımcı hizmetini (dmwappushservice) devre dışı bırakır.",
                TweakCategory.Privacy,
                TweakRisk.Guvenli,
                "dmwappushservice",
                desiredStartMode: 4,
                defaultRevertStartMode: 3),

            new RegistryTweak(
                "priv-allow-telemetry",
                "Sistem Telemetrisini En Aza İndir",
                "Windows veri toplama ilkesini minimum düzeye (0) çeker.",
                TweakCategory.Privacy,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 0)
                }),

            new RegistryTweak(
                "priv-advertising-id",
                "Reklam Kimliğini Kapat",
                "Uygulamaların reklam amaçlı izleme kimliği kullanmasını devre dışı bırakır.",
                TweakCategory.Privacy,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", RegistryValueKind.DWord, 0)
                }),

            new RegistryTweak(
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
                }),

            BuildTelemetryScheduledTasksTweak(),

            new RegistryTweak(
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
                })
        };
    }

    private static CommandTweak BuildTelemetryScheduledTasksTweak()
    {
        string[] taskPaths =
        {
            @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
            @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser Exp",
            @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
            @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
            @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
            @"\Microsoft\Windows\DiskDiagnostic\Microsoft-Windows-DiskDiagnosticDataCollector"
        };

        TweakState EvaluateStateViaCom()
        {
            var schedType = Type.GetTypeFromProgID("Schedule.Service");
            if (schedType == null)
                return TweakState.Unknown;

            dynamic svc = Activator.CreateInstance(schedType)!;
            svc.Connect();

            int foundCount = 0;
            int disabledCount = 0;

            foreach (var fullPath in taskPaths)
            {
                var lastSlash = fullPath.LastIndexOf('\\');
                if (lastSlash <= 0 || lastSlash >= fullPath.Length - 1)
                    continue;

                var folderPath = fullPath[..lastSlash];
                var taskName = fullPath[(lastSlash + 1)..];
                try
                {
                    var folder = svc.GetFolder(folderPath);
                    var task = folder.GetTask(taskName);
                    foundCount++;
                    if (!(bool)task.Enabled)
                        disabledCount++;
                }
                catch
                {
                    // Some tasks do not exist across every Windows 11 build (e.g. 24H2+ renamed appraiser).
                }
            }

            if (foundCount == 0)
                return TweakState.Unknown;

            return disabledCount == foundCount ? TweakState.Applied : TweakState.NotApplied;
        }

        TweakState EvaluateStateViaSchtasks()
        {
            int foundCount = 0;
            int disabledCount = 0;

            foreach (var tn in taskPaths)
            {
                try
                {
                    var res = ProcessRunner.RunSync("schtasks", $"/Query /TN \"{tn}\" /FO CSV /NH", 6000);
                    if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                        continue;

                    var firstLine = res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
                    var fields = firstLine.Split(',');
                    if (fields.Length == 0)
                        continue;

                    var status = fields[^1].Trim().Trim('"');
                    foundCount++;
                    if (status.Equals("Disabled", StringComparison.OrdinalIgnoreCase)
                        || status.Equals("Devre Dışı", StringComparison.OrdinalIgnoreCase)
                        || status.Equals("Devre Disi", StringComparison.OrdinalIgnoreCase))
                    {
                        disabledCount++;
                    }
                }
                catch
                {
                    // Ignore individual task query failures.
                }
            }

            if (foundCount == 0)
                return TweakState.Unknown;

            return disabledCount == foundCount ? TweakState.Applied : TweakState.NotApplied;
        }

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
                    var comState = EvaluateStateViaCom();
                    if (comState != TweakState.Unknown)
                        return comState;
                }
                catch
                {
                    // Fall back to schtasks.exe when COM Schedule.Service is unavailable.
                }

                var schtasksState = EvaluateStateViaSchtasks();
                if (schtasksState != TweakState.Unknown)
                    return schtasksState;

                return BackupStore.HasBackupForTweak("priv-sched-tasks") ? TweakState.Applied : TweakState.Unknown;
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
}
