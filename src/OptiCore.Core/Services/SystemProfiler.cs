using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ServiceProcess;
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
        var (ramTotal, ramSpeed, ramGen, ramXmp) = ReadRamInfo();
        var (rebarEnabled, rebarSizeMb) = ReadResizableBar(gpus);
        var cpuArchNote = AnalyzeCpuArchitecture(cpu.Name, cpu.Cores, cpu.Threads);
        var (osCaption, osBuild) = ReadOsInfo();
        var disks = ReadDisks();
        var adapter = ReadActiveAdapter();
        var isLaptop = DetectLaptop();
        var (powerGuid, powerName) = ReadActivePowerPlan();
        var biosDate = ReadBiosReleaseDate();
        var amdChipset = CheckAmdChipsetStatus(cpu.Vendor);
        var ssdTrim = ReadSsdTrimEnabled();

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
            RamGeneration = ramGen,
            RamXmpLikelyEnabled = ramXmp,
            ResizableBarEnabled = rebarEnabled,
            ResizableBarSizeMb = rebarSizeMb,
            CpuArchitectureNote = cpuArchNote,
            OsCaption = osCaption,
            OsBuild = osBuild,
            Disks = disks,
            SystemDriveIsSsd = disks.Count == 0 || disks.Any(d => d.IsSsd),
            ActiveAdapter = adapter,
            IsLaptop = isLaptop,
            ActivePowerPlanGuid = powerGuid,
            ActivePowerPlanName = powerName,
            BiosReleaseDate = biosDate,
            AmdChipsetStatus = amdChipset,
            SsdTrimEnabled = ssdTrim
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
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, AdapterRAM, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = (obj["Name"]?.ToString() ?? "Bilinmiyor").Trim();
                var compat = obj["AdapterCompatibility"]?.ToString() ?? "";
                var driver = obj["DriverVersion"]?.ToString() ?? "";
                var pnp = obj["PNPDeviceID"]?.ToString() ?? "";
                DateTime? driverDate = null;
                try
                {
                    var rawDate = obj["DriverDate"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(rawDate))
                        driverDate = ManagementDateTimeConverter.ToDateTime(rawDate).Date;
                }
                catch { }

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

                list.Add(new GpuInfo(name, vendor, driver, vram, pnp, driverDate));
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

    private static (long TotalBytes, int SpeedMhz, string Generation, bool? XmpLikely) ReadRamInfo()
    {
        long total = 0;
        int speed = 0;
        int smbiosType = 0;
        try
        {
            using var cs = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in cs.Get())
            {
                total = Convert.ToInt64(obj["TotalPhysicalMemory"] ?? 0);
                break;
            }

            using var mem = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
            foreach (ManagementObject obj in mem.Get())
            {
                var s = Convert.ToInt32(obj["ConfiguredClockSpeed"] ?? obj["Speed"] ?? 0);
                if (s > speed) speed = s;
                var t = Convert.ToInt32(obj["SMBIOSMemoryType"] ?? 0);
                if (t > 0 && smbiosType == 0) smbiosType = t;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"RAM bilgisi okunamadı: {ex.Message}");
        }

        string gen = smbiosType switch
        {
            34 => "DDR5",
            26 => "DDR4",
            24 => "DDR3",
            _ => ""
        };

        bool? xmp = (gen, speed) switch
        {
            ("DDR5", > 0) => speed > 4800,
            ("DDR4", > 0) => speed > 2666,
            ("DDR3", > 0) => speed > 1600,
            _ => null
        };

        return (total, speed, gen, xmp);
    }

    internal static string AnalyzeCpuArchitecture(string cpuName, int cores, int threads)
    {
        if (string.IsNullOrWhiteSpace(cpuName))
            return "";

        if (cpuName.Contains("7900X3D", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("7950X3D", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("9900X3D", StringComparison.OrdinalIgnoreCase)
            || cpuName.Contains("9950X3D", StringComparison.OrdinalIgnoreCase))
        {
            return "Çift CCD X3D: AMD 3D V-Cache için Dengeli plan + Oyun Modu önerilir.";
        }

        if (cpuName.Contains("X3D", StringComparison.OrdinalIgnoreCase))
        {
            return "Tek CCD 3D V-Cache: Yüksek/Nihai performans planı tam uyumludur.";
        }

        if (Regex.IsMatch(cpuName, @"Core(\(TM\)|™)?\s+Ultra", RegexOptions.IgnoreCase)
            || Regex.IsMatch(cpuName, @"\bi[3579]-1[234]\d{2}", RegexOptions.IgnoreCase))
        {
            return "Hibrit P+E çekirdek mimarisi (Windows 11 Thread Director aktif).";
        }

        return "";
    }

    private static (bool? Enabled, long? BarSizeMb) ReadResizableBar(List<GpuInfo> gpus)
    {
        try
        {
            if (gpus.Any(g => g.Vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase)))
            {
                var smiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
                if (File.Exists(smiPath))
                {
                    var res = ProcessRunner.RunSync(smiPath, "-q -d MEMORY", 3000);
                    if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
                    {
                        var barSection = Regex.Match(res.StdOut, @"BAR1 Memory Usage\s+Total\s*:\s*(\d+)\s*MiB", RegexOptions.IgnoreCase);
                        if (barSection.Success && long.TryParse(barSection.Groups[1].Value, out var barMb))
                        {
                            return (barMb > 256, barMb);
                        }
                    }
                }
            }

            var discrete = gpus.FirstOrDefault(g =>
                g.PnpDeviceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                && (g.Vendor is "AMD" or "Intel" or "NVIDIA"));
            if (discrete != null)
            {
                long maxBarMb = 0;
                using var allocs = new ManagementObjectSearcher("SELECT Antecedent, Dependent FROM Win32_PnPAllocatedResource");
                foreach (ManagementObject a in allocs.Get())
                {
                    var dep = a["Dependent"]?.ToString() ?? "";
                    var ant = a["Antecedent"]?.ToString() ?? "";
                    if (!dep.Contains(discrete.PnpDeviceId.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase)
                        && !dep.Contains(discrete.PnpDeviceId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!ant.Contains("Win32_DeviceMemoryAddress", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var m = Regex.Match(ant, @"StartingAddress=""(\d+)""");
                    if (!m.Success) continue;
                    using var addrSearcher = new ManagementObjectSearcher(
                        $"SELECT StartingAddress, EndingAddress FROM Win32_DeviceMemoryAddress WHERE StartingAddress={m.Groups[1].Value}");
                    foreach (ManagementObject addr in addrSearcher.Get())
                    {
                        ulong start = Convert.ToUInt64(addr["StartingAddress"] ?? 0);
                        ulong end = Convert.ToUInt64(addr["EndingAddress"] ?? 0);
                        if (end > start)
                        {
                            long mb = (long)((end - start + 1) / (1024UL * 1024UL));
                            if (mb > maxBarMb) maxBarMb = mb;
                        }
                    }
                }
                if (maxBarMb > 0)
                    return (maxBarMb > 256, maxBarMb);
            }
        }
        catch { }

        return (null, null);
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

    internal static bool IsVirtualOrFilterAdapter(string name, string description)
    {
        var combined = $"{name} {description}";
        string[] tokens =
        {
            "WFP", "LightWeight Filter", "QoS Packet Scheduler", "Wi-Fi Direct",
            "Virtual", "Hyper-V", "vEthernet", "Npcap", "Loopback", "TAP-Windows", "Teredo"
        };
        return tokens.Any(t => combined.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    public static NetworkAdapterInfo? ReadActiveAdapter()
    {
        try
        {
            var upNonLoopback = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .ToList();

            var candidate = upNonLoopback
                .Where(n => !IsVirtualOrFilterAdapter(n.Name, n.Description))
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .ThenByDescending(n => n.Speed)
                .FirstOrDefault()
                ?? upNonLoopback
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

    private static DateTime? ReadBiosReleaseDate()
    {
        try
        {
            using var bios = new ManagementObjectSearcher("SELECT ReleaseDate FROM Win32_BIOS");
            foreach (ManagementObject obj in bios.Get())
            {
                var raw = obj["ReleaseDate"]?.ToString();
                if (!string.IsNullOrWhiteSpace(raw))
                    return ManagementDateTimeConverter.ToDateTime(raw).Date;
            }
        }
        catch { }
        return null;
    }

    private static string CheckAmdChipsetStatus(string cpuVendor)
    {
        if (!string.Equals(cpuVendor, "AMD", StringComparison.OrdinalIgnoreCase))
            return "";
        try
        {
            string[] candidates = { "amd3dvcacheSvc", "AmdPPMSvc", "AMD Crash Defender Service" };
            bool foundAny = false;
            bool anyRunning = false;
            foreach (var name in candidates)
            {
                try
                {
                    using var sc = new ServiceController(name);
                    var st = sc.Status;
                    foundAny = true;
                    if (st == ServiceControllerStatus.Running)
                        anyRunning = true;
                }
                catch { }
            }
            if (anyRunning) return "3D V-Cache / AMD Chipset servisi aktif";
            if (foundAny) return "AMD Chipset servisi yüklü ancak durdurulmuş";
            return "AMD 3D V-Cache / Chipset servisi bulunamadı";
        }
        catch
        {
            return "";
        }
    }

    private static bool? ReadSsdTrimEnabled()
    {
        try
        {
            var res = ProcessRunner.RunSync("fsutil", "behavior query DisableDeleteNotify", 5000);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                var m = Regex.Match(res.StdOut, @"NTFS\s+DisableDeleteNotify\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                if (!m.Success)
                    m = Regex.Match(res.StdOut, @"DisableDeleteNotify\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out var val))
                    return val == 0;
            }
        }
        catch { }
        return null;
    }
}
