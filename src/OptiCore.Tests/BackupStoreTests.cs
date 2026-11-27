using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using OptiCore.Core.Infrastructure;
using Xunit;

namespace OptiCore.Tests;

[Collection("AppPathsIsolation")]
public sealed class BackupStoreTests
{
    [Fact]
    public void CustomBackup_EnsureGetSummaryAndPop_FollowsFirstWriteWins()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureCustomBackup("power-plan", "orig-guid-1", "pc-power-plan", "Önceki Güç Planı");
        BackupStore.EnsureCustomBackup("power-plan", "orig-guid-2", "pc-power-plan", "Önceki Güç Planı");

        Assert.Equal("orig-guid-1", BackupStore.GetCustomBackup("power-plan"));
        Assert.True(BackupStore.HasBackupForTweak("pc-power-plan"));
        Assert.True(BackupStore.HasBackupForTweak("PC-POWER-PLAN"));

        var summary = BackupStore.GetAllBackups();
        var row = Assert.Single(summary);
        Assert.Equal("Sistem Ayarı", row.Kind);
        Assert.Equal("orig-guid-1", row.OriginalState);

        var popped = BackupStore.PopCustomBackup("power-plan");
        Assert.Equal("orig-guid-1", popped);
        Assert.Null(BackupStore.GetCustomBackup("power-plan"));
        Assert.False(BackupStore.HasBackupForTweak("pc-power-plan"));
    }

    [Fact]
    public void ServiceBackup_EnsureAndPop_FollowsFirstWriteWins()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureServiceBackup("DiagTrack", startMode: 2, wasRunning: true, tweakId: "priv-diagtrack");
        BackupStore.EnsureServiceBackup("DiagTrack", startMode: 4, wasRunning: false, tweakId: "priv-diagtrack");

        Assert.True(BackupStore.HasBackupForTweak("priv-diagtrack"));

        var popped = BackupStore.PopServiceBackup("DiagTrack");
        Assert.NotNull(popped);
        Assert.Equal(2, popped.OriginalStartMode);
        Assert.True(popped.WasRunning);
        Assert.Null(BackupStore.PopServiceBackup("DiagTrack"));
        Assert.False(BackupStore.HasBackupForTweak("priv-diagtrack"));
    }

    [Fact]
    public void AtomicSave_ProducesValidJsonAndLeavesNoTempFiles()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureCustomBackup("k1", "v1", "t1", "Desc 1");
        BackupStore.EnsureCustomBackup("k2", "v2", "t2", "Desc 2");

        Assert.True(File.Exists(AppPaths.BackupFile));
        var json = File.ReadAllText(AppPaths.BackupFile);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("CustomItems", out var customItems));
        Assert.Equal(2, customItems.EnumerateObject().Count());

        var leftoverTmps = Directory.GetFiles(scope.DirectoryPath, "*.tmp");
        Assert.Empty(leftoverTmps);
    }

    [Fact]
    public void CorruptBackupJson_RecoversGracefullyAndAllowsSubsequentSaves()
    {
        using var scope = new TempDataDirScope();

        File.WriteAllText(AppPaths.BackupFile, "{ not-valid-json");

        Assert.False(BackupStore.HasBackupForTweak("any"));
        Assert.Empty(BackupStore.GetAllBackups());

        BackupStore.EnsureCustomBackup("recovered-key", "val", "recovered-tweak", "Recovered");
        Assert.Equal("val", BackupStore.GetCustomBackup("recovered-key"));
    }

    [Fact]
    public void SettingsStore_SaveUpdateAndReloadRoundtrip_LeavesNoTempFiles()
    {
        using var scope = new TempDataDirScope();

        SettingsStore.Update(s =>
        {
            s.CustomPingHosts.Add("8.8.8.8");
            s.ActiveWorkProfile = "Oyun";
            s.PendingReboot = true;
            s.Theme = "Light";
            s.Language = "en";
        });

        SettingsStore.ResetCache();
        var reloaded = SettingsStore.Load();

        Assert.Contains("8.8.8.8", reloaded.CustomPingHosts);
        Assert.Equal("Oyun", reloaded.ActiveWorkProfile);
        Assert.True(reloaded.PendingReboot);
        Assert.Equal("Light", reloaded.Theme);
        Assert.Equal("en", reloaded.Language);
        Assert.Empty(Directory.GetFiles(scope.DirectoryPath, "*.tmp"));
    }

    [Fact]
    public void SettingsStore_LegacySettingsWithoutThemeOrLanguage_DefaultsCleanly()
    {
        using var scope = new TempDataDirScope();
        File.WriteAllText(AppPaths.SettingsFile, """
        {
          "CustomPingHosts": ["1.1.1.1"],
          "AutoRamCleanEnabled": true,
          "MinimizeToTrayEnabled": true
        }
        """);

        SettingsStore.ResetCache();
        var loaded = SettingsStore.Load();

        Assert.Contains("1.1.1.1", loaded.CustomPingHosts);
        Assert.Equal("Dark", loaded.Theme);
        Assert.Equal("tr", loaded.Language);
    }

    [Fact]
    public void AppLogger_RotatesToPreviousLogWhenMaxBytesExceeded()
    {
        using var scope = new TempDataDirScope();
        AppLogger.MaxLogBytes = 256;

        for (int i = 0; i < 10; i++)
        {
            AppLogger.Info($"Log rotation test entry #{i} with enough payload text to exceed 256 bytes quickly.");
        }

        Assert.True(File.Exists(AppPaths.LogFile));
        Assert.True(File.Exists(AppPaths.PreviousLogFile));
        Assert.True(new FileInfo(AppPaths.PreviousLogFile).Length >= 256);
    }
}
