using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record ThermalSnapshot(
    bool Available,
    double? GpuTempC,
    double? GpuUtilPercent,
    int? GpuClockMhz,
    double? GpuPowerWatts,
    bool IsHot,
    bool IsThrottlingRisk,
    double? CpuTempC = null,
    string? GpuSource = null,
    string? CpuSource = null);

public static class ThermalMonitorService
{
    private const uint KmtqaiTypeAdapterPerfData = 62;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint hAdapter;
        public LUID AdapterLuid;
        public uint NumOfSources;
        public int bPresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 adapters);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO info);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER close);

    public static ThermalSnapshot Sample()
    {
        double? gpuTemp = null;
        double? gpuUtil = null;
        int? gpuClock = null;
        double? gpuPower = null;
        string? gpuSource = null;

        if (TryReadNvidiaSmi(out var nvTemp, out var nvUtil, out var nvClock, out var nvPower))
        {
            gpuTemp = nvTemp;
            gpuUtil = nvUtil;
            gpuClock = nvClock;
            gpuPower = nvPower;
            gpuSource = "NVIDIA SMI";
        }
        else if (TryReadD3dkmtGpuTemp(out var d3dTemp, out var d3dPower))
        {
            gpuTemp = d3dTemp;
            gpuPower = d3dPower;
            gpuSource = "WDDM D3DKMT";
        }

        var (cpuTemp, cpuSource) = ReadCpuTemp();

        bool available = gpuTemp.HasValue || gpuClock.HasValue || cpuTemp.HasValue;
        bool isHot = (gpuTemp >= 80.0) || (cpuTemp >= 85.0);
        bool isThrottling = (gpuTemp >= 88.0) || (cpuTemp >= 95.0);

        return new ThermalSnapshot(
            available,
            gpuTemp,
            gpuUtil,
            gpuClock,
            gpuPower,
            isHot,
            isThrottling,
            cpuTemp,
            gpuSource,
            cpuSource);
    }

    public static void Shutdown()
    {
        // All native/WMI/PerformanceCounter handles are scoped per sample and disposed immediately.
    }

    private static bool TryReadNvidiaSmi(out double? temp, out double? util, out int? clock, out double? power)
    {
        temp = null;
        util = null;
        clock = null;
        power = null;

        try
        {
            var smiPath = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!File.Exists(smiPath))
                return false;

            var res = ProcessRunner.RunSync(
                smiPath,
                "--query-gpu=temperature.gpu,utilization.gpu,clocks.current.graphics,power.draw --format=csv,noheader,nounits",
                timeoutMs: 2500);

            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                return false;

            var firstLine = res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            var parts = firstLine.Split(',');
            if (parts.Length < 4)
                return false;

            temp = double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var tVal) ? tVal : null;
            util = double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var uVal) ? uVal : null;
            clock = int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cVal) ? cVal : null;
            power = double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pVal) ? pVal : null;

            return temp.HasValue || clock.HasValue;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadD3dkmtGpuTemp(out double? bestTemp, out double? bestPowerWatts)
    {
        bestTemp = null;
        bestPowerWatts = null;
        IntPtr adaptersBuffer = IntPtr.Zero;
        IntPtr perfBuffer = IntPtr.Zero;
        var openHandles = new List<uint>();

        try
        {
            var enumArgs = new D3DKMT_ENUMADAPTERS2 { NumAdapters = 0, pAdapters = IntPtr.Zero };
            int status = D3DKMTEnumAdapters2(ref enumArgs);
            if (status != 0 || enumArgs.NumAdapters == 0 || enumArgs.NumAdapters > 32)
                return false;

            int adapterSize = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
            adaptersBuffer = Marshal.AllocHGlobal(adapterSize * (int)enumArgs.NumAdapters);
            enumArgs.pAdapters = adaptersBuffer;
            status = D3DKMTEnumAdapters2(ref enumArgs);
            if (status != 0 || enumArgs.NumAdapters == 0)
                return false;

            int perfSize = Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>();
            perfBuffer = Marshal.AllocHGlobal(perfSize);

            for (int i = 0; i < enumArgs.NumAdapters; i++)
            {
                var adapter = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(IntPtr.Add(adaptersBuffer, i * adapterSize));
                if (adapter.hAdapter != 0)
                    openHandles.Add(adapter.hAdapter);
            }

            foreach (var handle in openHandles)
            {
                var perfInit = new D3DKMT_ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 };
                Marshal.StructureToPtr(perfInit, perfBuffer, false);

                var query = new D3DKMT_QUERYADAPTERINFO
                {
                    hAdapter = handle,
                    Type = KmtqaiTypeAdapterPerfData,
                    pPrivateDriverData = perfBuffer,
                    PrivateDriverDataSize = (uint)perfSize
                };

                if (D3DKMTQueryAdapterInfo(ref query) != 0)
                    continue;

                var perf = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(perfBuffer);
                if (perf.Temperature is >= 100 and <= 1200)
                {
                    double tempC = Math.Round(perf.Temperature / 10.0, 1);
                    if (!bestTemp.HasValue || tempC > bestTemp.Value)
                    {
                        bestTemp = tempC;
                        bestPowerWatts = perf.Power > 0 && perf.Power < 10000 ? Math.Round(perf.Power / 10.0, 1) : null;
                    }
                }
            }

            return bestTemp.HasValue;
        }
        catch
        {
            return false;
        }
        finally
        {
            foreach (var handle in openHandles)
            {
                try
                {
                    var close = new D3DKMT_CLOSEADAPTER { hAdapter = handle };
                    D3DKMTCloseAdapter(ref close);
                }
                catch { }
            }
            if (perfBuffer != IntPtr.Zero) Marshal.FreeHGlobal(perfBuffer);
            if (adaptersBuffer != IntPtr.Zero) Marshal.FreeHGlobal(adaptersBuffer);
        }
    }

    private static (double? TempC, string? Source) ReadCpuTemp()
    {
        // 1. ACPI ThermalZone via root\wmi (often requires elevation or BIOS ACPI table support)
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"));
            double? maxTemp = null;
            foreach (ManagementObject obj in searcher.Get())
            {
                var raw = Convert.ToDouble(obj["CurrentTemperature"] ?? 0, CultureInfo.InvariantCulture);
                var c = Math.Round((raw / 10.0) - 273.15, 1);
                if (c is >= 15.0 and <= 115.0 && (!maxTemp.HasValue || c > maxTemp.Value))
                    maxTemp = c;
            }
            if (maxTemp.HasValue)
                return (maxTemp, "ACPI WMI");
        }
        catch { }

        // 2. CIMv2 Thermal Zone Information WMI class
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            double? maxTemp = null;
            foreach (ManagementObject obj in searcher.Get())
            {
                var raw = Convert.ToDouble(obj["Temperature"] ?? 0, CultureInfo.InvariantCulture);
                var c = NormalizeThermalZoneValue(raw);
                if (c.HasValue && (!maxTemp.HasValue || c.Value > maxTemp.Value))
                    maxTemp = c;
            }
            if (maxTemp.HasValue)
                return (maxTemp, "ThermalZone");
        }
        catch { }

        // 3. PerformanceCounter Thermal Zone Information fallback
        try
        {
            if (PerformanceCounterCategory.Exists("Thermal Zone Information"))
            {
                var cat = new PerformanceCounterCategory("Thermal Zone Information");
                double? maxTemp = null;
                foreach (var inst in cat.GetInstanceNames())
                {
                    try
                    {
                        using var pc = new PerformanceCounter("Thermal Zone Information", "Temperature", inst, true);
                        var c = NormalizeThermalZoneValue(pc.NextValue());
                        if (c.HasValue && (!maxTemp.HasValue || c.Value > maxTemp.Value))
                            maxTemp = c;
                    }
                    catch { }
                }
                if (maxTemp.HasValue)
                    return (maxTemp, "ThermalZone");
            }
        }
        catch { }

        return (null, null);
    }

    private static double? NormalizeThermalZoneValue(double raw)
    {
        if (raw <= 0) return null;
        double celsius = raw > 200.0 ? raw - 273.15 : raw;
        celsius = Math.Round(celsius, 1);
        return celsius is >= 15.0 and <= 115.0 ? celsius : null;
    }
}
