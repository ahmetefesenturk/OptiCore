using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;
using Xunit;

namespace OptiCore.Tests;

[Collection("AppPathsIsolation")]
public sealed class TroubleshooterAndV25Tests
{
    [Fact]
    public void Troubleshooter_CorrelatesEventsHappeningAfterBackupAsPreErrorSuspects()
    {
        var changeTimeLocal = DateTime.Now.AddMinutes(-20);
        var backups = new List<BackupSummaryRow>
        {
            new("Sistem Ayarı", "MPO Test Mode", "None", "gpu-mpo-off", changeTimeLocal, "key-mpo"),
            new("Sistem Ayarı", "DNS Server", "DHCP", "dns-custom", DateTime.Now.AddMinutes(-5), "key-dns")
        };

        var events = new List<RawSystemEvent>
        {
            new("System", "Display", 4101, 3, DateTime.UtcNow.AddMinutes(-2), "nvlddmkm stopped responding and has successfully recovered.")
        };

        var report = TroubleshooterService.AnalyzeEventEntries(events, backups);

        var gpuIssue = Assert.Single(report.Issues);
        Assert.Equal(TroubleshootSymptom.GpuGamesDisplay, gpuIssue.Symptom);
        var suspect = Assert.Single(gpuIssue.MatchingSuspects);
        Assert.Equal("gpu-mpo-off", suspect.TweakId);
        Assert.True(suspect.HappenedBeforeError);
        Assert.Contains("Yüksek", suspect.Likelihood, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Troubleshooter_GetSuspectsForSymptom_FiltersAndOrdersByRelevance()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureCustomBackup("k-wifi", "1", "net-wifi-bgscan-off", "Wi-Fi Scan");
        BackupStore.EnsureCustomBackup("k-power", "1", "net-wifi-power-max", "Wi-Fi Power");
        BackupStore.EnsureCustomBackup("k-mpo", "1", "gpu-mpo-off", "MPO Off");

        var netSuspects = TroubleshooterService.GetSuspectsForSymptom(TroubleshootSymptom.NetworkWifi);
        Assert.Equal(2, netSuspects.Count);
        Assert.Equal("net-wifi-bgscan-off", netSuspects[0].TweakId); // Higher base rank than net-wifi-power-max

        var allRecent = TroubleshooterService.GetSuspectsForSymptom(TroubleshootSymptom.RecentChanges);
        Assert.Equal(3, allRecent.Count);
    }

    [Fact]
    public void BackupStore_GetMostRecentAndExportBackupJson_WorkCorrectly()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureCustomBackup("first-k", "orig1", "pc-visual-fx", "First");
        System.Threading.Thread.Sleep(20);
        BackupStore.EnsureCustomBackup("second-k", "orig2", "pc-audio-ducking-off", "Second");

        var latest = BackupStore.GetMostRecentBackupChange();
        Assert.NotNull(latest);
        Assert.Equal("pc-audio-ducking-off", latest.Value.TweakId);

        var recent = BackupStore.GetRecentTweakIds(TimeSpan.FromMinutes(10));
        Assert.Equal(2, recent.Count);
        Assert.Equal("pc-audio-ducking-off", recent[0]);

        var exportPath = Path.Combine(scope.DirectoryPath, "exported-backup.json");
        BackupStore.ExportBackupJson(exportPath);
        Assert.True(File.Exists(exportPath));
        Assert.Contains("pc-audio-ducking-off", File.ReadAllText(exportPath));

        var firstRow = Assert.Single(BackupStore.GetBackupsForTweak("pc-visual-fx"));
        Assert.True(BackupStore.RestoreSingleBackupRow(firstRow));
        Assert.Empty(BackupStore.GetBackupsForTweak("pc-visual-fx"));
    }

    [Fact]
    public void StartupManager_IsProtectedScheduledTask_ProtectsWindowsAndAntiCheat()
    {
        Assert.True(StartupManager.IsProtectedScheduledTask(@"\Microsoft\Windows\Defrag\ScheduledDefrag", "defrag.exe"));
        Assert.True(StartupManager.IsProtectedScheduledTask(@"\Riot\VanguardTray", @"C:\Program Files\Riot Vanguard\vgtray.exe"));
        Assert.True(StartupManager.IsProtectedScheduledTask(@"\EasyAntiCheat\Helper", "eac.exe"));
        Assert.False(StartupManager.IsProtectedScheduledTask(@"\AdobeAAMUpdater-1.0", @"C:\Program Files (x86)\Common Files\Adobe\Updater.exe"));
    }

    [Fact]
    public void DiagnosticBundleService_ExportsZipWithExpectedEntries()
    {
        using var scope = new TempDataDirScope();
        AppLogger.Info("Diagnostic zip test log line");
        BackupStore.EnsureCustomBackup("test-diag", "orig", "pc-gamemode", "Game Mode");

        var zipPath = Path.Combine(scope.DirectoryPath, "diag-test.zip");
        var profile = new SystemProfile { CpuName = "Test CPU", OsCaption = "Windows 11" };

        DiagnosticBundleService.ExportDiagnosticZip(zipPath, profile);

        Assert.True(File.Exists(zipPath));
        using var zip = ZipFile.OpenRead(zipPath);
        var entryNames = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("system-profile.json", entryNames);
        Assert.Contains("system-health.json", entryNames);
        Assert.Contains("backups-summary.json", entryNames);
        Assert.Contains("log.txt", entryNames);
    }

    [Fact]
    public void NewV25Tweaks_ExistInCatalogAsSafeTweaks()
    {
        string[] expectedIds =
        {
            "pc-disk-idle-off",
            "pc-browser-bg-off",
            "pc-gamebar-off",
            "pc-audio-ducking-off",
            "gpu-vrr-opt",
            "net-dns-neg-cache"
        };

        foreach (var id in expectedIds)
        {
            var tweak = TweakCatalog.All.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(tweak);
            Assert.Equal(TweakRisk.Guvenli, tweak.Risk);
        }

        var widgetsTweak = Assert.IsType<CommandTweak>(TweakCatalog.All.First(t => t.Id == "pc-widgets-search-off"));
        Assert.Equal(TweakRisk.Guvenli, widgetsTweak.Risk);
        _ = widgetsTweak.GetState();
    }

    [Fact]
    public void PingTester_ReturnsExpectedIpv6PairsForKnownDnsProviders()
    {
        var cf = PingTester.GetIpv6Pair("1.1.1.1");
        Assert.NotNull(cf);
        Assert.Equal("2606:4700:4700::1111", cf.Value.Primary);
        Assert.Equal("2606:4700:4700::1001", cf.Value.Secondary);

        Assert.NotNull(PingTester.GetIpv6Pair("8.8.8.8"));
        Assert.NotNull(PingTester.GetIpv6Pair("9.9.9.9"));
        Assert.NotNull(PingTester.GetIpv6Pair("94.140.14.14"));
        Assert.Null(PingTester.GetIpv6Pair("192.168.1.1"));
    }

    [Fact]
    public void ProcessRunner_PowerShellSuppressesClixmlProgressOutput()
    {
        var res = ProcessRunner.RunPowerShellSync("Write-Progress -Activity 'Test' -Status 'Running' -PercentComplete 50; Write-Output 'OK'", 15000);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("OK", res.StdOut);
        Assert.DoesNotContain("CLIXML", res.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<Objs", res.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PingTester_HasOptiCoreDnsBackup_GuardsRevertWhenNoOptiCoreDnsChangeExists()
    {
        using var scope = new TempDataDirScope();

        Assert.False(PingTester.HasOptiCoreDnsBackup("Wi-Fi 2"));
        Assert.False(PingTester.RevertDnsServers(forceResetToDhcp: false));

        BackupStore.EnsureCustomBackup("DNS::Wi-Fi 2", "1.1.1.1", "dns-custom", "Test DNS");
        Assert.True(PingTester.HasOptiCoreDnsBackup("Wi-Fi 2"));
        Assert.False(PingTester.HasOptiCoreDnsBackup("Ethernet"));
    }

    [Fact]
    public void Troubleshooter_RevertChangeById_ClearsStaleOrphanBackupRowsForCatalogTweak()
    {
        using var scope = new TempDataDirScope();

        BackupStore.EnsureCustomBackup("stale-widget-key", "1", "pc-widgets-search-off", "Legacy TaskbarDa");
        Assert.Single(BackupStore.GetBackupsForTweak("pc-widgets-search-off"));

        var reverted = TroubleshooterService.RevertChangeById("pc-widgets-search-off");
        Assert.True(reverted);
        Assert.Empty(BackupStore.GetBackupsForTweak("pc-widgets-search-off"));
    }

    [Fact]
    public void PingTester_IsBuiltInWindows11DohServer_ProtectsFactoryTemplates()
    {
        Assert.True(PingTester.IsBuiltInWindows11DohServer("1.1.1.1"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("1.0.0.1"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("8.8.8.8"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("8.8.4.4"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("9.9.9.9"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("2606:4700:4700::1111"));
        Assert.True(PingTester.IsBuiltInWindows11DohServer("2001:4860:4860::8888"));

        Assert.False(PingTester.IsBuiltInWindows11DohServer("94.140.14.14"));
        Assert.False(PingTester.IsBuiltInWindows11DohServer("94.140.15.15"));
        Assert.False(PingTester.IsBuiltInWindows11DohServer("192.168.1.1"));
    }

    [Fact]
    public void SystemProfiler_IsVirtualOrFilterAdapter_ExcludesWfpAndWifiDirect()
    {
        Assert.True(SystemProfiler.IsVirtualOrFilterAdapter(
            "Yerel Ağ Bağlantısı* 6-WFP Native MAC Layer LightWeight Filter-0000",
            "WFP Native MAC Layer LightWeight Filter"));
        Assert.True(SystemProfiler.IsVirtualOrFilterAdapter(
            "Yerel Ağ Bağlantısı* 11",
            "Microsoft Wi-Fi Direct Virtual Adapter"));

        Assert.False(SystemProfiler.IsVirtualOrFilterAdapter(
            "Wi-Fi 2",
            "MediaTek Wi-Fi 6 MT7902LEN Wireless LAN Card"));
        Assert.False(SystemProfiler.IsVirtualOrFilterAdapter(
            "Ethernet",
            "Realtek PCIe GbE Family Controller"));
    }

    [Fact]
    public void NetworkTweaks_RscOff_IsAdvancedRiskToProtectWifi6Throughput()
    {
        var tweak = TweakCatalog.All.First(t => t.Id == "net-rsc-off");
        Assert.Equal(TweakRisk.Gelismis, tweak.Risk);
    }
}
