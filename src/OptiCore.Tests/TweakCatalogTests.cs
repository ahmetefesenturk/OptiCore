using System;
using System.Collections.Generic;
using System.Linq;
using OptiCore.Core.Models;
using OptiCore.Core.Tweaks;
using Xunit;

namespace OptiCore.Tests;

public sealed class TweakCatalogTests
{
    [Fact]
    public void Catalog_ContainsAllExpectedTweaksWithUniqueIdsAndMetadata()
    {
        var all = TweakCatalog.All;

        Assert.Equal(64, all.Count);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tweak in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(tweak.Id));
            Assert.True(ids.Add(tweak.Id), $"Duplicate tweak ID detected: {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(tweak.Title));
            Assert.False(string.IsNullOrWhiteSpace(tweak.Description));
        }

        foreach (TweakCategory category in Enum.GetValues<TweakCategory>())
        {
            Assert.Contains(all, t => t.Category == category);
        }
    }

    [Fact]
    public void Catalog_HardwareApplicabilityRespondsToProfileFlags()
    {
        var ssdProfile = new SystemProfile { SystemDriveIsSsd = true };
        var hddProfile = new SystemProfile { SystemDriveIsSsd = false };

        var sysMain = Assert.Single(TweakCatalog.All, t => t.Id == "pc-sysmain");
        if (ServiceHelper.ServiceExists("SysMain"))
        {
            Assert.True(sysMain.Applicable(ssdProfile));
            Assert.False(sysMain.Applicable(hddProfile));
        }

        var nvidiaProfile = new SystemProfile
        {
            Gpus = new List<GpuInfo> { new("RTX 5070", "NVIDIA", "1.0", 12L * 1024 * 1024 * 1024, "PCI\\VEN_10DE") }
        };
        var amdProfile = new SystemProfile
        {
            Gpus = new List<GpuInfo> { new("RX 7800 XT", "AMD", "1.0", 16L * 1024 * 1024 * 1024, "PCI\\VEN_1002") }
        };

        var nvTel = Assert.Single(TweakCatalog.All, t => t.Id == "gpu-nv-telemetry");
        if (ServiceHelper.ServiceExists("NvTelemetryContainer"))
        {
            Assert.True(nvTel.Applicable(nvidiaProfile));
            Assert.False(nvTel.Applicable(amdProfile));
        }

        var ethProfile = new SystemProfile
        {
            ActiveAdapter = new NetworkAdapterInfo("Ethernet", "Intel", "{GUID}", IsWifi: false, IsEthernet: true, 1_000_000_000, Array.Empty<string>())
        };
        var wifiProfile = new SystemProfile
        {
            ActiveAdapter = new NetworkAdapterInfo("Wi-Fi", "Intel", "{GUID}", IsWifi: true, IsEthernet: false, 866_000_000, Array.Empty<string>())
        };

        var eeeTweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-eee-off");
        Assert.True(eeeTweak.Applicable(ethProfile));
        Assert.False(eeeTweak.Applicable(wifiProfile));

        var nagleTweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-nagle");
        Assert.True(nagleTweak.Applicable(ethProfile));
        Assert.False(nagleTweak.Applicable(wifiProfile));

        var rscTweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-rsc-off");
        Assert.True(rscTweak.Applicable(ethProfile));
        Assert.True(rscTweak.Applicable(wifiProfile));

        var bgAppsTweak = Assert.Single(TweakCatalog.All, t => t.Id == "pc-bg-apps");
        Assert.Equal(TweakRisk.Orta, bgAppsTweak.Risk);

        var bbr2Tweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-tcp-bbr2");
        Assert.Equal(TweakRisk.Orta, bbr2Tweak.Risk);

        var rxBloatTweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-tcp-bufferbloat-rx");
        Assert.Equal(TweakRisk.Orta, rxBloatTweak.Risk);

        var bgThrottleTweak = Assert.Single(TweakCatalog.All, t => t.Id == "net-qos-bg-throttle");
        Assert.Equal(TweakRisk.Guvenli, bgThrottleTweak.Risk);
        Assert.Contains("Medal.exe", NetworkTweaks.BackgroundThrottleExes);
        Assert.Contains("MedalEncoder.exe", NetworkTweaks.BackgroundThrottleExes);
        Assert.Contains("Overwolf.exe", NetworkTweaks.BackgroundThrottleExes);
        Assert.Contains("OverwolfBrowser.exe", NetworkTweaks.BackgroundThrottleExes);

        foreach (var wifiId in new[] { "net-wifi-power-max", "net-wifi-roam-power", "net-wifi-pref-5ghz", "net-wifi-bgscan-off" })
        {
            var wifiTweak = Assert.Single(TweakCatalog.All, t => t.Id == wifiId);
            Assert.True(wifiTweak.Applicable(wifiProfile));
            Assert.False(wifiTweak.Applicable(ethProfile));
        }
    }

    [Fact]
    public void Catalog_NoServiceTweakTargetsProtectedSystemService()
    {
        foreach (var serviceTweak in TweakCatalog.All.OfType<ServiceTweak>())
        {
            Assert.False(
                ServiceHelper.IsProtectedService(serviceTweak.ServiceName),
                $"ServiceTweak '{serviceTweak.Id}' targets protected service '{serviceTweak.ServiceName}'.");
        }
    }
}
