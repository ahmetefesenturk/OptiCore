using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OptiCore.Core.Infrastructure;

public sealed class AppSettings
{
    public List<string> CustomPingHosts { get; set; } = new();
    public List<string> MyGameExes { get; set; } = new();
    public List<string> DefenderExclusionFolders { get; set; } = new();
    public bool AutoRamCleanEnabled { get; set; }
    public bool AutoGameBoostEnabled { get; set; }
    public bool MinimizeToTrayEnabled { get; set; }
    public DateTime? LastRamCleanUtc { get; set; }
    public double LastRamFreedMb { get; set; }
    public bool BackgroundDownloadsPaused { get; set; }
    public bool PendingReboot { get; set; }
    public string ActiveWorkProfile { get; set; } = "";
}

public static class SettingsStore
{
    private static readonly object SyncLock = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static AppSettings? _cached;

    public static AppSettings Load()
    {
        lock (SyncLock)
        {
            if (_cached != null)
                return CloneUnsafe(_cached);

            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    var json = File.ReadAllText(AppPaths.SettingsFile);
                    _cached = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
                    return CloneUnsafe(_cached);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Ayarlar okunamadı: {ex.Message}");
            }
            _cached = new AppSettings();
            return CloneUnsafe(_cached);
        }
    }

    public static void Save(AppSettings settings)
    {
        lock (SyncLock)
        {
            _cached = CloneUnsafe(settings);
            try
            {
                var json = JsonSerializer.Serialize(settings, JsonOpts);
                AtomicFile.WriteAllText(AppPaths.SettingsFile, json);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Ayarlar kaydedilemedi: {ex.Message}");
            }
        }
    }

    internal static void ResetCache()
    {
        lock (SyncLock)
        {
            _cached = null;
        }
    }

    public static void Update(Action<AppSettings> mutator)
    {
        lock (SyncLock)
        {
            var s = Load();
            mutator(s);
            Save(s);
        }
    }

    private static AppSettings CloneUnsafe(AppSettings src) => new()
    {
        CustomPingHosts = new List<string>(src.CustomPingHosts),
        MyGameExes = new List<string>(src.MyGameExes),
        DefenderExclusionFolders = new List<string>(src.DefenderExclusionFolders),
        AutoRamCleanEnabled = src.AutoRamCleanEnabled,
        AutoGameBoostEnabled = src.AutoGameBoostEnabled,
        MinimizeToTrayEnabled = src.MinimizeToTrayEnabled,
        LastRamCleanUtc = src.LastRamCleanUtc,
        LastRamFreedMb = src.LastRamFreedMb,
        BackgroundDownloadsPaused = src.BackgroundDownloadsPaused,
        PendingReboot = src.PendingReboot,
        ActiveWorkProfile = src.ActiveWorkProfile
    };
}
