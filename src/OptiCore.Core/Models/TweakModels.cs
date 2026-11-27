using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace OptiCore.Core.Models;

public enum TweakCategory
{
    Pc,
    Network,
    Gpu,
    Dev,
    Privacy
}

public enum TweakRisk
{
    Guvenli,
    Orta,
    Gelismis
}

public enum TweakState
{
    Applied,
    NotApplied,
    Unknown
}

public sealed record GpuInfo(
    string Name,
    string Vendor,
    string DriverVersion,
    long VramBytes,
    string PnpDeviceId,
    DateTime? DriverDate = null)
{
    public string VramDisplay => VramBytes > 0
        ? $"{VramBytes / (1024.0 * 1024 * 1024):F1} GB"
        : "Bilinmiyor";
}

public sealed record DiskInfo(
    string FriendlyName,
    string MediaType,
    bool IsSsd,
    long SizeBytes)
{
    public string SizeDisplay => SizeBytes > 0
        ? $"{SizeBytes / (1024.0 * 1024 * 1024):F0} GB"
        : "-";
}

public sealed record NetworkAdapterInfo(
    string Name,
    string InterfaceDescription,
    string InterfaceGuid,
    bool IsWifi,
    bool IsEthernet,
    long SpeedBps,
    string[] DnsServers)
{
    public string SpeedDisplay => SpeedBps > 0
        ? (SpeedBps >= 1_000_000_000 ? $"{SpeedBps / 1_000_000_000.0:F1} Gbps" : $"{SpeedBps / 1_000_000.0:F0} Mbps")
        : "Bilinmiyor";
}

public sealed class SystemProfile
{
    public string CpuName { get; init; } = "Bilinmiyor";
    public string CpuVendor { get; init; } = "Unknown";
    public int CpuCores { get; init; }
    public int CpuThreads { get; init; }
    public int CpuMaxClockMhz { get; init; }
    public List<GpuInfo> Gpus { get; init; } = new();
    public long TotalRamBytes { get; init; }
    public int RamSpeedMhz { get; init; }
    public string RamGeneration { get; init; } = "";
    public bool? RamXmpLikelyEnabled { get; init; }
    public bool? ResizableBarEnabled { get; init; }
    public long? ResizableBarSizeMb { get; init; }
    public string CpuArchitectureNote { get; init; } = "";
    public string OsCaption { get; init; } = "Windows 11";
    public string OsBuild { get; init; } = "";
    public List<DiskInfo> Disks { get; init; } = new();
    public bool SystemDriveIsSsd { get; init; } = true;
    public NetworkAdapterInfo? ActiveAdapter { get; init; }
    public bool IsLaptop { get; init; }
    public string ActivePowerPlanGuid { get; init; } = "";
    public string ActivePowerPlanName { get; init; } = "";
    public DateTime? BiosReleaseDate { get; init; }
    public string AmdChipsetStatus { get; init; } = "";
    public bool? SsdTrimEnabled { get; init; }

    public bool HasNvidiaGpu => Gpus.Exists(g => g.Vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase));
    public bool HasAmdGpu => Gpus.Exists(g => g.Vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase));
    public bool HasIntelGpu => Gpus.Exists(g => g.Vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase));

    public string TotalRamDisplay => TotalRamBytes > 0
        ? $"{TotalRamBytes / (1024.0 * 1024 * 1024):F1} GB"
        : "Bilinmiyor";
}

public interface ITweak
{
    string Id { get; }
    string Title { get; }
    string Description { get; }
    TweakCategory Category { get; }
    TweakRisk Risk { get; }
    bool RequiresReboot { get; }
    string? WarningNote => null;
    bool Applicable(SystemProfile profile);
    TweakState GetState();
    void Apply();
    void Revert();
}

public sealed record RegistryEntrySpec(
    RegistryHive Hive,
    string SubKey,
    string ValueName,
    RegistryValueKind Kind,
    object DesiredValue);
