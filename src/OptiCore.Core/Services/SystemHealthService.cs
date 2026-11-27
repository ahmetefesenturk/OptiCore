using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed record SystemHealthSnapshot(
    bool? VbsEnabled,
    bool? HvciMemoryIntegrityEnabled,
    bool? MemoryCompressionEnabled,
    long PageFileAllocatedMb,
    long PageFileUsedMb,
    bool HibernationEnabled);

public static class SystemHealthService
{
    public static SystemHealthSnapshot Collect()
    {
        var (vbs, hvci) = ReadDeviceGuard();
        var memComp = ReadMemoryCompression();
        var (pfAlloc, pfUsed) = ReadPageFile();
        var hiber = ReadHibernationEnabled();
        return new SystemHealthSnapshot(vbs, hvci, memComp, pfAlloc, pfUsed, hiber);
    }

    private static (bool? Vbs, bool? Hvci) ReadDeviceGuard()
    {
        bool? vbs = null;
        bool? hvci = null;

        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\DeviceGuard");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard"));
            foreach (ManagementObject obj in searcher.Get())
            {
                var status = Convert.ToInt32(obj["VirtualizationBasedSecurityStatus"] ?? 0);
                vbs = status == 2;
                if (obj["SecurityServicesRunning"] is uint[] services)
                {
                    hvci = services.Contains(2u);
                }
                else if (obj["SecurityServicesRunning"] is int[] intServices)
                {
                    hvci = intServices.Contains(2);
                }
                else
                {
                    hvci = false;
                }
                break;
            }
        }
        catch { }

        if (hvci == null)
        {
            try
            {
                var reg = RegistryHelper.ReadValue(
                    RegistryHive.LocalMachine,
                    @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity",
                    "Enabled");
                if (reg != null)
                    hvci = Convert.ToInt32(reg) == 1;
            }
            catch { }
        }

        return (vbs, hvci);
    }

    private static bool? ReadMemoryCompression()
    {
        try
        {
            var res = ProcessRunner.RunPowerShellSync("(Get-MMAgent).MemoryCompression", 8000);
            if (res.ExitCode == 0 && bool.TryParse(res.StdOut.Trim(), out var b))
                return b;
        }
        catch { }

        // Fallback for non-elevated runs where Get-MMAgent fails with Access Denied.
        try
        {
            var procs = Process.GetProcessesByName("Memory Compression");
            var hasProcess = procs.Length > 0;
            foreach (var p in procs)
                p.Dispose();
            return hasProcess;
        }
        catch
        {
            return null;
        }
    }

    private static (long AllocatedMb, long UsedMb) ReadPageFile()
    {
        long alloc = 0;
        long used = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT AllocatedBaseSize, CurrentUsage FROM Win32_PageFileUsage");
            foreach (ManagementObject obj in searcher.Get())
            {
                alloc += Convert.ToInt64(obj["AllocatedBaseSize"] ?? 0);
                used += Convert.ToInt64(obj["CurrentUsage"] ?? 0);
            }
        }
        catch { }
        return (alloc, used);
    }

    public static bool ReadHibernationEnabled()
    {
        try
        {
            if (File.Exists(@"C:\hiberfil.sys")) return true;
            var reg = RegistryHelper.ReadValue(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
            if (reg != null) return Convert.ToInt32(reg) == 1;
        }
        catch { }
        return false;
    }
}
