using System;
using System.Linq;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public enum WorkProfileMode
{
    Balanced,
    Gaming,
    Developer
}

public sealed record WorkProfileResult(
    WorkProfileMode Mode,
    string DisplayName,
    string Summary);

public static class WorkProfileService
{
    private const string BalancedPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    public static WorkProfileResult ApplyProfile(WorkProfileMode mode, SystemProfile profile)
    {
        RestorePointService.EnsureSessionRestorePoint(out _);
        var map = TweakCatalog.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

        void EnsureApplied(string id)
        {
            try
            {
                if (map.TryGetValue(id, out var t) && t.Applicable(profile) && t.GetState() != TweakState.Applied)
                    t.Apply();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Çalışma profili ayarı atlandı ({id}): {ex.Message}");
            }
        }

        switch (mode)
        {
            case WorkProfileMode.Gaming:
            {
                EnsureApplied("pc-power-plan");
                EnsureApplied("pc-gamemode");
                EnsureApplied("pc-gamedvr");
                EnsureApplied("pc-mmcss-games");
                var prep = GameBoostService.PrepareForGaming();
                SettingsStore.Update(s => s.ActiveWorkProfile = "Oyun");
                AppLogger.Info("Çalışma profili değiştirildi: Oyun");
                return new WorkProfileResult(
                    mode,
                    "Oyun",
                    $"Kalıcı oyun ayarları (Güç planı, Oyun Modu, MMCSS), arka plan indirme duraklatma, DNS temizliği ve Standby RAM ({prep.Memory.FreedMb:F0} MB) uygulandı.");
            }

            case WorkProfileMode.Developer:
            {
                if (SettingsStore.Load().BackgroundDownloadsPaused)
                    NetworkMonitor.ResumeBackgroundDownloads();

                EnsureApplied("pc-power-plan");
                EnsureApplied("dev-mode");
                EnsureApplied("dev-long-paths");
                EnsureApplied("gpu-tdr-delay");

                if (SettingsStore.Load().DefenderExclusionFolders.Count > 0)
                    EnsureApplied("dev-defender-exclusions");

                SettingsStore.Update(s => s.ActiveWorkProfile = "Geliştirici");
                AppLogger.Info("Çalışma profili değiştirildi: Geliştirici");
                return new WorkProfileResult(
                    mode,
                    "Geliştirici",
                    "Yüksek güç planı, Geliştirici Modu, uzun yollar (260+) ve GPU TDR koruması aktif edildi.");
            }

            default:
            {
                NetworkMonitor.ResumeBackgroundDownloads();
                ProcessRunner.RunSync("powercfg", $"-setactive {BalancedPlanGuid}", 8000);
                SettingsStore.Update(s => s.ActiveWorkProfile = "Dengeli");
                AppLogger.Info("Çalışma profili değiştirildi: Dengeli");
                return new WorkProfileResult(
                    WorkProfileMode.Balanced,
                    "Dengeli",
                    "Dengeli güç planı ve arka plan hizmetleri aktif edildi.");
            }
        }
    }
}
