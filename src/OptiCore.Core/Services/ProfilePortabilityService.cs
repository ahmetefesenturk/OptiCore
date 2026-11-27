using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed class OptiCoreExportProfile
{
    public string FormatVersion { get; set; } = "1.1";
    public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
    public List<string> AppliedTweakIds { get; set; } = new();
    public List<string> CustomPingHosts { get; set; } = new();
    public bool AutoRamCleanEnabled { get; set; }
    public bool AutoGameBoostEnabled { get; set; }
}

public sealed record ProfileImportResult(int AppliedCount, int SkippedAdvancedCount, int SkippedInapplicableCount);

public static class ProfilePortabilityService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static OptiCoreExportProfile ExportProfile(string filePath, SystemProfile profile)
    {
        var s = SettingsStore.Load();
        var appliedIds = TweakCatalog.All
            .Where(t => t.Applicable(profile) && t.GetState() == TweakState.Applied)
            .Select(t => t.Id)
            .ToList();

        var export = new OptiCoreExportProfile
        {
            AppliedTweakIds = appliedIds,
            CustomPingHosts = s.CustomPingHosts.ToList(),
            AutoRamCleanEnabled = s.AutoRamCleanEnabled,
            AutoGameBoostEnabled = s.AutoGameBoostEnabled
        };

        File.WriteAllText(filePath, JsonSerializer.Serialize(export, JsonOpts));
        AppLogger.Info($"Profil dışa aktarıldı: {filePath} ({appliedIds.Count} ayar)");
        return export;
    }

    public static ProfileImportResult ImportProfile(string filePath, SystemProfile profile, bool allowAdvanced)
    {
        var json = File.ReadAllText(filePath);
        var data = JsonSerializer.Deserialize<OptiCoreExportProfile>(json, JsonOpts)
            ?? throw new InvalidDataException("Geçersiz profil dosyası.");

        RestorePointService.EnsureSessionRestorePoint(out _);

        var byId = TweakCatalog.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        int applied = 0, skippedAdv = 0, skippedInapp = 0;

        foreach (var id in data.AppliedTweakIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!byId.TryGetValue(id, out var tweak)) continue;
            if (!tweak.Applicable(profile)) { skippedInapp++; continue; }
            if (tweak.Risk == TweakRisk.Gelismis && !allowAdvanced) { skippedAdv++; continue; }

            if (tweak.GetState() != TweakState.Applied)
                tweak.Apply();
            applied++;
        }

        SettingsStore.Update(s =>
        {
            foreach (var h in data.CustomPingHosts)
            {
                if (!string.IsNullOrWhiteSpace(h) && !s.CustomPingHosts.Contains(h, StringComparer.OrdinalIgnoreCase))
                    s.CustomPingHosts.Add(h.Trim());
            }
            s.AutoRamCleanEnabled = data.AutoRamCleanEnabled;
            s.AutoGameBoostEnabled = data.AutoGameBoostEnabled;
        });

        AppLogger.Info($"Profil içe aktarıldı: {applied} ayar uygulandı, {skippedAdv} gelişmiş atlandı.");
        return new ProfileImportResult(applied, skippedAdv, skippedInapp);
    }
}
