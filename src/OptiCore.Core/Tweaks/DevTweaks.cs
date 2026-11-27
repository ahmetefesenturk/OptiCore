using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

internal static class DevTweaks
{
    internal static IEnumerable<ITweak> Build()
    {
        return new ITweak[]
        {
            new RegistryTweak(
                "dev-mode",
                "Windows Geliştirici Modu",
                "Symlink oluşturma ve geliştirici araçları için Windows Geliştirici Modunu açar.",
                TweakCategory.Dev,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowDevelopmentWithoutDevLicense", RegistryValueKind.DWord, 1)
                }),

            new RegistryTweak(
                "dev-long-paths",
                "Uzun Dosya Yollarını Etkinleştir (260+ Karakter)",
                "Unreal Engine, Unity ve C++ derlemelerinde uzun yol hatalarını önler.",
                TweakCategory.Dev,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", RegistryValueKind.DWord, 1)
                }),

            BuildDefenderExclusionsTweak()
        };
    }

    private static CommandTweak BuildDefenderExclusionsTweak()
    {
        string[] devProcesses =
        {
            "devenv.exe", "MSBuild.exe", "UnrealEditor.exe", "Unity.exe",
            "cl.exe", "link.exe", "ShaderCompileWorker.exe"
        };

        return new CommandTweak(
            "dev-defender-exclusions",
            "Geliştirici Araçları & Proje Klasörü Defender Dışlaması",
            "Visual Studio, Unity, Unreal ve seçili proje klasörlerini gerçek zamanlı tarama dışı bırakarak derlemeyi hızlandırır.",
            TweakCategory.Dev,
            TweakRisk.Gelismis,
            false,
            warningNote: "Seçilen klasörler ve derleyici işlemleri Defender taramasından muaf tutulur (korumayı azaltır).",
            getState: () =>
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Processes", false);
                    if (key == null) return TweakState.Unknown;
                    return key.GetValueNames().Any(n => n.Equals("devenv.exe", StringComparison.OrdinalIgnoreCase))
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                var settings = SettingsStore.Load();
                var procList = string.Join(",", devProcesses.Select(p => $"'{p}'"));
                ProcessRunner.RunPowerShellSync($"Add-MpPreference -ExclusionProcess {procList}");
                foreach (var folder in settings.DefenderExclusionFolders)
                {
                    if (Directory.Exists(folder))
                    {
                        var escaped = folder.Replace("'", "''");
                        ProcessRunner.RunPowerShellSync($"Add-MpPreference -ExclusionPath '{escaped}'");
                    }
                }
                BackupStore.EnsureCustomBackup("dev-defender-exclusions", "applied", "dev-defender-exclusions", "Defender Geliştirici Dışlamaları");
            },
            revert: () =>
            {
                var settings = SettingsStore.Load();
                var procList = string.Join(",", devProcesses.Select(p => $"'{p}'"));
                ProcessRunner.RunPowerShellSync($"Remove-MpPreference -ExclusionProcess {procList} -ErrorAction SilentlyContinue");
                foreach (var folder in settings.DefenderExclusionFolders)
                {
                    var escaped = folder.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Remove-MpPreference -ExclusionPath '{escaped}' -ErrorAction SilentlyContinue");
                }
                BackupStore.PopCustomBackup("dev-defender-exclusions");
            });
    }
}
