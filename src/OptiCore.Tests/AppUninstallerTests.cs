using System;
using System.Collections.Generic;
using OptiCore.Core.Services;
using Xunit;

namespace OptiCore.Tests;

public sealed class AppUninstallerTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\SomeApp\\uninstall.exe\" /S", @"C:\Program Files\SomeApp\uninstall.exe")]
    [InlineData("C:\\Games\\TestApp\\unins000.exe /SILENT", @"C:\Games\TestApp\unins000.exe")]
    [InlineData("MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}", "MsiExec.exe")]
    [InlineData("", null)]
    public void ExtractExecutablePath_ParsesQuotedAndUnquotedUninstallCommands(string command, string? expected)
    {
        Assert.Equal(expected, AppUninstallerService.ExtractExecutablePath(command));
    }

    [Fact]
    public void IsSafeLeftoverCandidate_BlocksProtectedAndInstalledAppsAndAllowsOrphans()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Blender", "blenderfoundation", "OBS", "obs-studio"
        };

        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("Microsoft", @"C:\Program Files\Microsoft", installed));
        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("NVIDIA Corporation", @"C:\ProgramData\NVIDIA Corporation", installed));
        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("Riot Vanguard", @"C:\Program Files\Riot Vanguard", installed));
        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("Blender Foundation", @"C:\Program Files\Blender Foundation", installed));
        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("obs-studio", @"C:\Users\Test\AppData\Roaming\obs-studio", installed));
        Assert.False(AppUninstallerService.IsSafeLeftoverCandidate("Windows", @"C:\Windows", installed));

        Assert.True(AppUninstallerService.IsSafeLeftoverCandidate("OldDeletedGame", @"C:\ProgramData\OldDeletedGame", installed));
    }
}
