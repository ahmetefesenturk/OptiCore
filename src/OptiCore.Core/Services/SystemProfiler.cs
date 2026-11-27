using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Services;

public static class SystemProfiler
{
    public static SystemProfile Collect()
    {
        var cpu = ReadCpuInfo();
        var gpus = ReadGpus();
        var (ramTotal, ramSpeed) = ReadRamInfo();
        var (osCaption, osBuild) = ReadOsInfo();
        var disks = ReadDisks();
        var adapter = ReadActiveAdapter();
        var isLaptop = DetectLaptop();
        var (powerGuid, powerName) = ReadActivePowerPlan();

        return new SystemProfile
        {
            CpuName = cpu.Name,
            CpuVendor = cpu.Vendor,
            CpuCores = cpu.Cores,
            CpuThreads = cpu.Threads,
            CpuMaxClockMhz = cpu.MaxClock,
            Gpus = gpus,
            TotalRamBytes = ramTotal,
            RamSpeedMhz = ramSpeed,
            OsCaption = osCaption,
            OsBuild = osBuild,
            Disks = disks,
            SystemDriveIsSsd = disks.Count == 0 || disks.Any(d => d.IsSsd),
            ActiveAdapter = adapter,
            IsLaptop = isLaptop,
            ActivePowerPlanGuid = powerGuid,
            ActivePowerPlanName = powerName
        };
    }

    private static (string Name, string Vendor, int Cores, int Threads, int MaxClock) ReadCpuInfo()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = (obj["Name"]?.ToString() ?? "Bilinmiyor").Trim();
                var mfg = (obj["Manufacturer"]?.ToString() ?? "").Trim();
                var vendor = mfg.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                    ? "AMD"
                    : mfg.Contains("Intel", StringComparison.OrdinalIgnoreCase) || name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                        ? "Intel"
                        : mfg;
                var cores = Convert.ToInt32(obj["NumberOfCores"] ?? 0);
                var threads = Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? 0);
                var clock = Convert.ToInt32(obj["MaxClockSpeed"] ?? 0);
                return (name, vendor, cores, threads, clock);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"CPU bilgisi okunamadı: {ex.Message}");
        }
        return ("Bilinmiyor", "Unknown", 0, 0, 0);
    }

    private static List<GpuInfo> ReadGpus()
    {
        var list = new List<GpuInfo>();
        try
        {
            var regVramMap = ReadRegistryVramMap();
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, DriverVersion, AdapterRAM, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = (obj["Name"]?.ToString() ?? "Bilinmiyor").Trim();
                var compat = obj["AdapterCompatibility"]?.ToString() ?? "";
                var driver = obj["DriverVersion"]?.ToString() ?? "";
                var pnp = obj["PNPDeviceID"]?.ToString() ?? "";

                var vendor = DetectGpuVendor(name, compat);
                long vram = 0;

                if (regVramMap.TryGetValue(name, out var qwSize) && qwSize > 0)
                {
                    vram = qwSize;
                }
                else if (obj["AdapterRAM"] != null)
                {
                    vram = Convert.ToInt64(obj["AdapterRAM"]);
                }

                list.Add(new GpuInfo(name, vendor, driver, vram, pnp));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"GPU bilgisi okunamadı: {ex.Message}");
        }
        return list;
    }

    private static string DetectGpuVendor(string name, string compat)
    {
        var combined = $"{name} {compat}";
        if (combined.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (combined.Contains("AMD", StringComparison.OrdinalIgnoreCase) || combined.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return "AMD";
        if (combined.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "Intel";
        return "Diğer";
    }

    private static Dictionary<string, long> ReadRegistryVramMap()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string classPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var classKey = hklm.OpenSubKey(classPath);
            if (classKey == null) return map;

            foreach (var sub in classKey.GetSubKeyNames())
            {
                if (!sub.StartsWith("0", StringComparison.Ordinal)) continue;
                using var adapterKey = classKey.OpenSubKey(sub);
                if (adapterKey == null) continue;
                var desc = adapterKey.GetValue("DriverDesc")?.ToString();
                var qwObj = adapterKey.GetValue("HardwareInformation.qwMemorySize");
                if (string.IsNullOrEmpty(desc) || qwObj == null) continue;

                long size = qwObj switch
                {
                    long l => l,
                    int i => i,
                    byte[] bytes when bytes.Length >= 8 => BitConverter.ToInt64(bytes, 0),
                    byte[] bytes when bytes.Length >= 4 => BitConverter.ToUInt32(bytes, 0),
                    _ => 0
                };
                if (size > 0) map[desc] = size;
            }
        }
        catch { }
        return map;
    }

    private static (long TotalBytes, int SpeedMhz) ReadRamInfo()
    {
        long total = 0;
        int speed = 0;
        try
        {
            using var cs = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in cs.Get())
            {
                total = Convert.ToInt64(obj["TotalPhysicalMemory"] ?? 0);
                break;
            }

            using var mem = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory");
            foreach (ManagementObject obj in mem.Get())
            {
                var s = Convert.ToInt32(obj["ConfiguredClockSpeed"] ?? obj["Speed"] ?? 0);
                if (s > speed) speed = s;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"RAM bilgisi okunamadı: {ex.Message}");
        }
        return (total, speed);
    }

    private static (string Caption, string Build) ReadOsInfo()
    {
        try
        {
            using var os = new ManagementObjectSearcher("SELECT Caption, BuildNumber FROM Win32_OperatingSystem");
            foreach (ManagementObject obj in os.Get())
            {
                return (obj["Caption"]?.ToString()?.Trim() ?? "Windows 11", obj["BuildNumber"]?.ToString() ?? "");
            }
        }
        catch { }
        return ("Windows 11", Environment.OSVersion.Version.Build.ToString());
    }

    private static List<DiskInfo> ReadDisks()
    {
        var list = new List<DiskInfo>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT FriendlyName, MediaType, Size FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["FriendlyName"]?.ToString() ?? "Disk";
                var media = Convert.ToInt32(obj["MediaType"] ?? 0);
                var size = Convert.ToInt64(obj["Size"] ?? 0);
                var isSsd = media == 4;
                var mediaText = media switch
                {
                    3 => "HDD",
                    4 => "SSD",
                    5 => "SCM",
                    _ => name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || name.Contains("SSD", StringComparison.OrdinalIgnoreCase)
                        ? "SSD"
                        : "Bilinmiyor"
                };
                if (media == 0 && mediaText == "SSD") isSsd = true;
                list.Add(new DiskInfo(name, mediaText, isSsd, size));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Disk bilgisi okunamadı: {ex.Message}");
        }
        return list;
    }

    public static NetworkAdapterInfo? ReadActiveAdapter()
    {
        try
        {
            var candidate = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .ThenByDescending(n => n.Speed)
                .FirstOrDefault();

            if (candidate == null) return null;

            var props = candidate.GetIPProperties();
            var dns = props.DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .ToArray();

            var isWifi = candidate.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            var isEth = candidate.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                || candidate.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet
                || candidate.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT;

            return new NetworkAdapterInfo(
                candidate.Name,
                candidate.Description,
                candidate.Id,
                isWifi,
                isEth,
                candidate.Speed,
                dns);
        }
        catch
        {
            return null;
        }
    }

    private static bool DetectLaptop()
    {
        try
        {
            int[] laptopChassis = [8, 9, 10, 14, 31, 32];
            using var enc = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (ManagementObject obj in enc.Get())
            {
                if (obj["ChassisTypes"] is ushort[] types && types.Any(t => laptopChassis.Contains(t)))
                    return true;
            }

            using var bat = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_Battery");
            if (bat.Get().Count > 0) return true;
        }
        catch { }
        return false;
    }

    public static (string Guid, string Name) ReadActivePowerPlan()
    {
        try
        {
            var res = ProcessRunner.RunSync("powercfg", "/getactivescheme", 5000);
            var match = Regex.Match(res.StdOut, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]+)\)");
            if (match.Success)
                return (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value.Trim());
        }
        catch { }
        return ("", "Bilinmiyor");
    }
}
