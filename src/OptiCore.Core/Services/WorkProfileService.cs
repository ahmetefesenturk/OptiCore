using System;
using System.Collections.Generic;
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
            if (map.TryGetValue(id, out var t) && t.Applicable(profile) && t.GetState() != TweakState.Applied)
                t.Apply();
        }

        switch (mode)
        {
            case WorkProfileMode.Gaming:
            {
                EnsureApplied("pc-power-plan");
                var boost = GameBoostService.StartSession(SettingsStore.Load().MyGameExes);
                SettingsStore.Update(s => s.ActiveWorkProfile = "Oyun");
                AppLogger.Info("Çalışma profili değiştirildi: Oyun");
                return new WorkProfileResult(
                    mode,
                    "Oyun",
                    $"Maksimum güç planı, 0.5 ms zamanlayıcı, indirme duraklatma ve Standby RAM ({boost.Memory.FreedMb:F0} MB) etkinleştirildi.");
            }

            case WorkProfileMode.Developer:
            {
                if (GameBoostService.IsSessionActive)
                    GameBoostService.EndSession();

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
                if (GameBoostService.IsSessionActive)
                    GameBoostService.EndSession();

                TimerResolutionService.DisableHighPrecision();
                ProcessRunner.RunSync("powercfg", $"-setactive {BalancedPlanGuid}", 8000);
                SettingsStore.Update(s => s.ActiveWorkProfile = "Dengeli");
                AppLogger.Info("Çalışma profili değiştirildi: Dengeli");
                return new WorkProfileResult(
                    WorkProfileMode.Balanced,
                    "Dengeli",
                    "Dengeli güç planı, standart zamanlayıcı ve arka plan hizmetleri aktif edildi.");
            }
        }
    }
}
