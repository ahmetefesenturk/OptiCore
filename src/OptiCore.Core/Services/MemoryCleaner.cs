using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record MemoryStatusSnapshot(
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    int UsedPercent)
{
    public double TotalGb => TotalPhysicalBytes / (1024.0 * 1024 * 1024);
    public double AvailableGb => AvailablePhysicalBytes / (1024.0 * 1024 * 1024);
    public double UsedGb => TotalGb - AvailableGb;
    public double AvailablePercent => TotalPhysicalBytes > 0 ? AvailablePhysicalBytes * 100.0 / TotalPhysicalBytes : 0;
}

public sealed record MemoryCleanResult(
    MemoryStatusSnapshot Before,
    MemoryStatusSnapshot After,
    double FreedMb,
    int TrimmedProcessCount,
    bool StandbyPurged);

public static class MemoryCleaner
{
    private const int SystemMemoryListInformation = 80;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int SystemInformationClass, ref int SystemInformation, int SystemInformationLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        IntPtr PreviousState,
        IntPtr ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static MemoryStatusSnapshot GetMemoryStatus()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
            return new MemoryStatusSnapshot(0, 0, 0);

        return new MemoryStatusSnapshot(
            (long)mem.ullTotalPhys,
            (long)mem.ullAvailPhys,
            (int)mem.dwMemoryLoad);
    }

    public static MemoryCleanResult Clean(bool standbyOnly = false)
    {
        var before = GetMemoryStatus();

        EnablePrivilege("SeProfileSingleProcessPrivilege");
        EnablePrivilege("SeIncreaseQuotaPrivilege");

        var trimmed = 0;
        if (!standbyOnly)
        {
            var fgPid = SafeProcessHelper.GetForegroundPid();
            var myGameNames = new HashSet<string>(
                SettingsStore.Load().MyGameExes.Select(p => Path.GetFileNameWithoutExtension(p)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var proc in Process.GetProcesses())
            {
                IntPtr hProc = IntPtr.Zero;
                try
                {
                    if (proc.Id == fgPid
                        || SafeProcessHelper.IsProtectedOrAntiCheat(proc.ProcessName, proc.Id)
                        || SafeProcessHelper.IsGameEngineOrDevTool(proc.ProcessName)
                        || myGameNames.Contains(proc.ProcessName))
                    {
                        continue;
                    }

                    hProc = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                    if (hProc != IntPtr.Zero && EmptyWorkingSet(hProc))
                        trimmed++;
                }
                catch
                {
                    // Protected or exited process; skip safely
                }
                finally
                {
                    if (hProc != IntPtr.Zero) CloseHandle(hProc);
                    proc.Dispose();
                }
            }
        }

        var purged = false;
        try
        {
            var cmdModified = MemoryFlushModifiedList;
            var r1 = NtSetSystemInformation(SystemMemoryListInformation, ref cmdModified, sizeof(int));

            var cmdStandby = MemoryPurgeStandbyList;
            var r2 = NtSetSystemInformation(SystemMemoryListInformation, ref cmdStandby, sizeof(int));

            var cmdLow = MemoryPurgeLowPriorityStandbyList;
            var r3 = NtSetSystemInformation(SystemMemoryListInformation, ref cmdLow, sizeof(int));

            purged = r1 == 0 || r2 == 0 || r3 == 0;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Standby RAM temizleme hatası: {ex.Message}");
        }

        var after = GetMemoryStatus();
        var freedMb = Math.Max(0, (after.AvailablePhysicalBytes - before.AvailablePhysicalBytes) / (1024.0 * 1024));

        SettingsStore.Update(s =>
        {
            s.LastRamCleanUtc = DateTime.UtcNow;
            s.LastRamFreedMb = Math.Round(freedMb, 1);
        });

        AppLogger.Info($"RAM temizlendi (standbyOnly={standbyOnly}): {trimmed} işlem kırpıldı, Standby={purged}, açılan={freedMb:F0} MB");
        return new MemoryCleanResult(before, after, freedMb, trimmed, purged);
    }

    private static void EnablePrivilege(string privilegeName)
    {
        try
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TokenAdjustPrivileges | TokenQuery, out var token))
                return;
            try
            {
                if (!LookupPrivilegeValue(null, privilegeName, out var luid))
                    return;

                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privileges = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SePrivilegeEnabled }
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch { }
    }
}
