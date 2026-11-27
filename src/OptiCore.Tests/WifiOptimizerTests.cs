using System;
using System.Collections.Generic;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;
using Xunit;

namespace OptiCore.Tests;

public sealed class WifiOptimizerTests
{
    [Fact]
    public void ParseNetshInterfaceOutput_Detects5GhzDfsChannelAndWeakSignal()
    {
        const string sample = """
            Name                   : Wi-Fi 2
            Description            : MediaTek Wi-Fi 6 MT7902LEN Wireless LAN Card
            State                  : connected
            SSID                   : TestRouter-5G
            AP BSSID               : 52:ff:20:82:5d:c4
            Band                   : 5 GHz
            Channel                : 64
            Radio type             : 802.11ax
            Receive rate (Mbps)    : 324.3
            Transmit rate (Mbps)   : 324
            Signal                 : 60%
            Rssi                   : -72
            """;

        var info = WifiOptimizerService.ParseNetshInterfaceOutput(sample, autoConfigEnabled: true);

        Assert.True(info.Connected);
        Assert.Equal("Wi-Fi 2", info.InterfaceName);
        Assert.Equal("Wi-Fi 6 / 6E", info.WifiGeneration);
        Assert.Equal(64, info.Channel);
        Assert.True(info.IsDfsChannel);
        Assert.Equal(-72, info.RssiDbm);
        Assert.Contains(info.Warnings, w => w.Contains("DFS"));
        Assert.Contains(info.Warnings, w => w.Contains("Sinyal gücü düşük"));
    }

    [Fact]
    public void ParseNetshInterfaceOutput_WarnsOn24Ghz()
    {
        const string sample = """
            Name                   : Wi-Fi
            State                  : connected
            SSID                   : Home24
            Band                   : 2.4 GHz
            Channel                : 6
            Radio type             : 802.11n
            Signal                 : 90%
            Rssi                   : -50
            """;

        var info = WifiOptimizerService.ParseNetshInterfaceOutput(sample, autoConfigEnabled: false);

        Assert.True(info.Connected);
        Assert.False(info.IsDfsChannel);
        Assert.False(info.AutoConfigEnabled);
        Assert.Contains(info.Warnings, w => w.Contains("2.4 GHz"));
        Assert.Contains(info.Warnings, w => w.Contains("taraması duraklatılmış"));
    }

    [Fact]
    public void ParseBssidScanOutput_RecommendsCleanLeastCongestedChannels()
    {
        const string scanSample = """
            SSID 1 : NetA
                BSSID 1                 : aa:bb:cc:dd:ee:01
                     Band               : 2.4 GHz
                     Channel            : 1
                BSSID 2                 : aa:bb:cc:dd:ee:02
                     Band               : 5 GHz
                     Channel            : 36
            SSID 2 : NetB
                BSSID 1                 : aa:bb:cc:dd:ee:03
                     Band               : 2.4 GHz
                     Channel            : 6
                BSSID 2                 : aa:bb:cc:dd:ee:04
                     Band               : 5 GHz
                     Channel            : 64
            """;

        var result = WifiOptimizerService.ParseBssidScanOutput(scanSample, currentChannel: 64, currentBand: "5 GHz");

        Assert.Equal(4, result.TotalNetworksFound);
        Assert.Equal("11", result.Recommended24Ghz);
        Assert.Equal("40", result.Recommended5Ghz);
        Assert.Contains(result.Channels, c => c.Channel == 64 && c.IsDfs && c.IsCurrentChannel);
    }

    [Fact]
    public void NicDriverEnumHelper_ResolvesMediaTekAndIntelDriverEnumsCorrectly()
    {
        var mediatekRoam = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0"] = "1. Disabled",
            ["1"] = "2. Lowest",
            ["2"] = "3. Medium-Low",
            ["3"] = "4. Medium",
            ["5"] = "6. Highest"
        };
        var intelRoam = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["1"] = "1. Lowest",
            ["2"] = "2. Medium-Low",
            ["3"] = "3. Medium",
            ["5"] = "5. Highest"
        };
        var prefBand = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0"] = "1. No Preference",
            ["1"] = "2. Prefer 2.4GHz band",
            ["2"] = "3. Prefer 5GHz band",
            ["3"] = "4. Prefer 6GHz band"
        };
        var txPower = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0"] = "1. Highest",
            ["1"] = "2. Medium",
            ["2"] = "3. Lowest"
        };
        var mimoPower = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["0"] = "Auto SMPS",
            ["2"] = "No SMPS"
        };

        Assert.Equal("1", NicDriverEnumHelper.ResolveEnumValue(mediatekRoam, "Lowest", "Minimum", "Min", "Disabled"));
        Assert.Equal("1", NicDriverEnumHelper.ResolveEnumValue(intelRoam, "Lowest", "Minimum", "Min", "Disabled"));
        Assert.Equal("2", NicDriverEnumHelper.ResolveEnumValue(prefBand, "Prefer 5GHz", "5GHz", "5 GHz"));
        Assert.Equal("0", NicDriverEnumHelper.ResolveEnumValue(txPower, "Highest", "100%", "Maximum"));
        Assert.Equal("2", NicDriverEnumHelper.ResolveEnumValue(mimoPower, "No SMPS", "Disabled", "Off"));
    }
}
