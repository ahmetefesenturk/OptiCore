using System;
using System.Collections.Generic;
using System.Linq;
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
                {
                    tweak.Revert();
                    foreach (var remaining in BackupStore.GetBackupsForTweak(tweak.Id))
                    {
                        try
                        {
                            BackupStore.RestoreSingleBackupRow(remaining);
                        }
                        catch (Exception remEx)
                        {
                            AppLogger.Warn($"Eski yedek satırı geri yüklenemedi, kayıttan düşülüyor ({remaining.Target}): {remEx.Message}");
                            BackupStore.RemoveBackupRow(remaining);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Geri alma uyarısı ({tweak.Id}): {ex.Message}");
            }
        }
        Services.NetworkMonitor.ResumeBackgroundDownloads();
        Services.PingTester.RevertDnsServers(forceResetToDhcp: false);
        Services.NetworkDiagnostics.RevertMtu();
        foreach (var blockedExe in Services.NetworkMonitor.GetOptiCoreBlockedExeNames())
        {
            Services.NetworkMonitor.UnblockProcessOutbound(blockedExe);
        }
        foreach (var gameExe in SettingsStore.Load().MyGameExes.ToList())
        {
            BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", gameExe);
            BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", gameExe);
        }
        foreach (var taskRow in BackupStore.GetBackupsForTweak("startup-task"))
        {
            try
            {
                if (taskRow.BackupKey.StartsWith("startup-task::", StringComparison.OrdinalIgnoreCase))
                {
                    var taskPath = taskRow.BackupKey["startup-task::".Length..];
                    var action = string.Equals(taskRow.OriginalState, "disabled", StringComparison.OrdinalIgnoreCase) ? "/DISABLE" : "/ENABLE";
                    ProcessRunner.RunSync("schtasks", $"/Change /TN \"{taskPath}\" {action}", 8000);
                    BackupStore.PopCustomBackup(taskRow.BackupKey);
                }
            }
            catch { }
        }
        AppLogger.Info("Tüm optimizasyon ayarları geri alındı.");
    }

    private static List<ITweak> BuildAll()
    {
        var list = new List<ITweak>();
        list.AddRange(PcTweaks.Build());
        list.AddRange(PrivacyTweaks.Build());
        list.AddRange(NetworkTweaks.Build());
        list.AddRange(GpuTweaks.Build());
        list.AddRange(DevTweaks.Build());
        return list;
    }
}
