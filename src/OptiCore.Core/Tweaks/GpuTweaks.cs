using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

internal static class GpuTweaks
{
    internal static IEnumerable<ITweak> Build()
    {
        return new ITweak[]
        {
            new RegistryTweak(
                "gpu-tdr-delay",
                "GPU TDR Zaman Aşımını Artır (Geliştirici)",
                "Ağır shader derlemesi veya Unreal/Unity editör yükünde sürücü sıfırlanmasını (TdrDelay=10s) önler.",
                TweakCategory.Gpu,
                TweakRisk.Guvenli,
                true,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", RegistryValueKind.DWord, 10)
                }),

            new RegistryTweak(
                "gpu-mpo-off",
                "MPO (Multi-Plane Overlay) Devre Dışı Bırak",
                "Bazı ekran kartlarında oyun ve tarayıcı geçişlerindeki titreme/takılmayı (stutter) giderir.",
                TweakCategory.Gpu,
                TweakRisk.Gelismis,
                true,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", RegistryValueKind.DWord, 5)
                },
                warningNote: "Yalnızca ekran titremesi veya takılma yaşıyorsanız uygulayın."),

            new ServiceTweak(
                "gpu-nv-telemetry",
                "NVIDIA Telemetri Hizmetini Kapat",
                "NVIDIA'nın arka plan telemetri toplama hizmetini (NvTelemetryContainer) devre dışı bırakır.",
                TweakCategory.Gpu,
                TweakRisk.Guvenli,
                "NvTelemetryContainer",
                desiredStartMode: 4,
                defaultRevertStartMode: 2,
                applicable: p => p.HasNvidiaGpu),

            BuildGpuMsiModeTweak(),
            BuildVrrOptTweak()
        };
    }

    private static CommandTweak BuildVrrOptTweak()
    {
        const string regPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string valueName = "DirectXUserGlobalSettings";
        const string flag = "VRROptimizeEnable=1;";

        return new CommandTweak(
            "gpu-vrr-opt",
            "Windows 11 VRR (G-Sync / FreeSync) Pencereli Optimizasyonu",
            "Pencereli ve kenarlıksız oyunlarda değişken yenileme hızı (VRR) akıcılığını artırır.",
            TweakCategory.Gpu,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var val = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                return val.Contains("VRROptimizeEnable=1", StringComparison.OrdinalIgnoreCase)
                    ? TweakState.Applied
                    : TweakState.NotApplied;
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.CurrentUser, regPath, valueName, "gpu-vrr-opt", "VRR Pencereli Optimizasyonu");
                var current = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                if (!current.Contains("VRROptimizeEnable=1", StringComparison.OrdinalIgnoreCase))
                {
                    var updated = current.Replace("VRROptimizeEnable=0;", "", StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(updated) && !updated.EndsWith(';')) updated += ";";
                    updated += flag;
                    RegistryHelper.WriteValue(RegistryHive.CurrentUser, regPath, valueName, RegistryValueKind.String, updated);
                }
            },
            revert: () =>
            {
                var current = RegistryHelper.ReadValue(RegistryHive.CurrentUser, regPath, valueName)?.ToString() ?? "";
                if (current.Contains("SwapEffectUpgradeEnable=1", StringComparison.OrdinalIgnoreCase))
                {
                    var cleaned = current.Replace("VRROptimizeEnable=1;", "", StringComparison.OrdinalIgnoreCase)
                                         .Replace("VRROptimizeEnable=1", "", StringComparison.OrdinalIgnoreCase);
                    RegistryHelper.WriteValue(RegistryHive.CurrentUser, regPath, valueName, RegistryValueKind.String, cleaned);
                    // Only remove backup entry for gpu-vrr-opt without clobbering SwapEffectUpgradeEnable
                    var rows = BackupStore.GetBackupsForTweak("gpu-vrr-opt");
                    foreach (var row in rows)
                        BackupStore.RemoveBackupRow(row);
                }
                else
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.CurrentUser, regPath, valueName);
                }
            });
    }

    private static CommandTweak BuildGpuMsiModeTweak()
    {
        static string? FindDiscreteGpuPnpId()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController");
                string? fallbackPci = null;
                foreach (ManagementObject obj in searcher.Get())
                {
                    var pnp = obj["PNPDeviceID"]?.ToString() ?? "";
                    var name = obj["Name"]?.ToString() ?? "";
                    if (!pnp.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) continue;
                    fallbackPci ??= pnp;
                    if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Arc", StringComparison.OrdinalIgnoreCase))
                    {
                        return pnp;
                    }
                }
                return fallbackPci;
            }
            catch { return null; }
        }

        string? cachedPnp = null;
        bool pnpChecked = false;
        string? GetMsiSubKey()
        {
            if (!pnpChecked)
            {
                cachedPnp = FindDiscreteGpuPnpId();
                pnpChecked = true;
            }
            return string.IsNullOrEmpty(cachedPnp)
                ? null
                : $@"SYSTEM\CurrentControlSet\Enum\{cachedPnp}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
        }

        return new CommandTweak(
            "gpu-msi-mode",
            "GPU MSI Mode (Düşük Kesme Gecikmesi)",
            "Ekran kartı sürücü kesmelerini MSI moduna geçirerek DPC gecikmesini azaltır.",
            TweakCategory.Gpu,
            TweakRisk.Gelismis,
            true,
            applicable: p => p.Gpus.Any(g => g.PnpDeviceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)),
            warningNote: "Modern RTX/RX GPU'larda genellikle açıktır; yeniden başlatma gerektirir.",
            getState: () =>
            {
                var subKey = GetMsiSubKey();
                if (subKey == null) return TweakState.Unknown;
                var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, subKey, "MSISupported");
                if (val == null) return TweakState.NotApplied;
                return Convert.ToInt32(val, CultureInfo.InvariantCulture) == 1 ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                var subKey = GetMsiSubKey() ?? throw new InvalidOperationException("PCI ekran kartı bulunamadı.");
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, subKey, "MSISupported", "gpu-msi-mode", "GPU MSI Mode");
                RegistryHelper.WriteValue(RegistryHive.LocalMachine, subKey, "MSISupported", RegistryValueKind.DWord, 1);
            },
            revert: () =>
            {
                var subKey = GetMsiSubKey();
                if (subKey != null)
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, subKey, "MSISupported");
            });
    }
}
