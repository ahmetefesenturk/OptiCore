using System;
using System.IO;
using OptiCore.Core.Services;
using Xunit;

namespace OptiCore.Tests;

public sealed class GameScannerTests
{
    [Fact]
    public void ParseEpicManifestDirectory_DetectsCompletedGamesAndSkipsIncompleteOrEngines()
    {
        var root = Path.Combine(Path.GetTempPath(), $"OptiCore-EpicTest-{Guid.NewGuid():N}");
        var manifests = Path.Combine(root, "Manifests");
        var gameDir = Path.Combine(root, "GameOne");
        var engineDir = Path.Combine(root, "UE_5.8", "Engine", "Binaries", "Win64");
        Directory.CreateDirectory(manifests);
        Directory.CreateDirectory(gameDir);
        Directory.CreateDirectory(engineDir);

        try
        {
            var gameExe = Path.Combine(gameDir, "AwesomeGame.exe");
            var engineExe = Path.Combine(engineDir, "UnrealEditor.exe");
            File.WriteAllBytes(gameExe, Array.Empty<byte>());
            File.WriteAllBytes(engineExe, Array.Empty<byte>());

            File.WriteAllText(Path.Combine(manifests, "game1.item"), $$"""
            {
              "bIsIncompleteInstall": false,
              "DisplayName": "Awesome Game",
              "InstallLocation": "{{gameDir.Replace("\\", "\\\\")}}",
              "LaunchExecutable": "AwesomeGame.exe",
              "AppCategories": ["games"]
            }
            """);

            File.WriteAllText(Path.Combine(manifests, "incomplete.item"), $$"""
            {
              "bIsIncompleteInstall": true,
              "DisplayName": "Incomplete Game",
              "InstallLocation": "{{gameDir.Replace("\\", "\\\\")}}",
              "LaunchExecutable": "AwesomeGame.exe"
            }
            """);

            File.WriteAllText(Path.Combine(manifests, "engine.item"), $$"""
            {
              "bIsIncompleteInstall": false,
              "DisplayName": "Unreal Engine",
              "InstallLocation": "{{Path.Combine(root, "UE_5.8").Replace("\\", "\\\\")}}",
              "LaunchExecutable": "Engine/Binaries/Win64/UnrealEditor.exe",
              "AppCategories": ["engines/ue5", "engines"]
            }
            """);

            var found = GpuMonitor.ParseEpicManifestDirectory(manifests);
            var single = Assert.Single(found);
            Assert.Equal("Awesome Game", single.Name);
            Assert.Equal("Epic Games", single.Platform);
            Assert.Equal(gameExe, single.ExePath, ignoreCase: true);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ParseRiotInstallsJson_DetectsValorantAndLeagueOfLegends()
    {
        var root = Path.Combine(Path.GetTempPath(), $"OptiCore-RiotTest-{Guid.NewGuid():N}");
        var lolDir = Path.Combine(root, "League of Legends");
        var valDir = Path.Combine(root, "VALORANT", "live");
        Directory.CreateDirectory(Path.Combine(lolDir, "Game"));
        Directory.CreateDirectory(Path.Combine(valDir, "ShooterGame", "Binaries", "Win64"));

        try
        {
            var lolExe = Path.Combine(lolDir, "Game", "League of Legends.exe");
            var valExe = Path.Combine(valDir, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
            File.WriteAllBytes(lolExe, Array.Empty<byte>());
            File.WriteAllBytes(valExe, Array.Empty<byte>());

            var json = $$"""
            {
              "associated_client": {
                "{{lolDir.Replace("\\", "/")}}/": "C:/Riot Games/Riot Client/RiotClientServices.exe",
                "{{valDir.Replace("\\", "/")}}/": "C:/Riot Games/Riot Client/RiotClientServices.exe"
              }
            }
            """;

            var found = GpuMonitor.ParseRiotInstallsJson(json);
            Assert.Equal(2, found.Count);
            Assert.All(found, item => Assert.Equal("Riot Games", item.Platform));
            Assert.Contains(found, item => item.Name == "League of Legends" && item.ExePath.Equals(lolExe, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(found, item => item.Name == "VALORANT" && item.ExePath.Equals(valExe, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
