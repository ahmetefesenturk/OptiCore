using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Tweaks;

namespace OptiCore.Core.Services;

public sealed record NetworkProcessUsage(
    int Pid,
    string ProcessName,
    string ExePath,
    double DownloadKbPerSec,
    double UploadKbPerSec,
    bool IsFlaggedBackground,
    bool IsBlockedByFirewall,
    bool IsProtected,
    bool SpeedMeasured);

public sealed class NetworkMonitor : IDisposable
{
    private const string SessionName = "OptiCoreNet";

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "explorer", "OptiCore"
    };

    private static readonly HashSet<string> FlaggedBackgroundProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive", "Dropbox", "GoogleDriveFS", "steam", "steamwebhelper",
        "EpicGamesLauncher", "EpicWebHelper", "EADesktop",
        "Battle.net", "Agent", "msedge", "MicrosoftEdgeUpdate", "GoogleUpdate",
        "Teams", "ms-teams", "Skype", "Spotify", "AdobeUpdateService", "Creative Cloud",
        "CCXProcess", "CoreSync", "UbisoftConnect", "upc"
    };

    private readonly object _etwLock = new();
    private readonly ConcurrentDictionary<int, (long Down, long Up)> _counters = new();
    private TraceEventSession? _session;
    private Thread? _etwThread;
    private volatile bool _running;
    private volatile bool _etwActive;

    public bool IsSpeedMeasured => _etwActive;

    public void Start()
    {
        lock (_etwLock)
        {
            if (_running) return;
            _running = true;

            try
            {
                try
                {
                    using var stale = TraceEventSession.GetActiveSession(SessionName);
                    stale?.Stop();
                }
                catch { }

                _session = new TraceEventSession(SessionName) { StopOnDispose = true };
                _session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);

                _session.Source.Kernel.TcpIpRecv += data => AddBytes(data.ProcessID, down: data.size, up: 0);
                _session.Source.Kernel.TcpIpSend += data => AddBytes(data.ProcessID, down: 0, up: data.size);
                _session.Source.Kernel.UdpIpRecv += data => AddBytes(data.ProcessID, down: data.size, up: 0);
                _session.Source.Kernel.UdpIpSend += data => AddBytes(data.ProcessID, down: 0, up: data.size);

                _etwActive = true;
                _etwThread = new Thread(() =>
                {
                    try
                    {
                        _session?.Source.Process();
                    }
                    catch
                    {
                        _etwActive = false;
                    }
                })
                {
                    IsBackground = true,
                    Name = "OptiCore-ETW-Net"
                };
                _etwThread.Start();
            }
            catch (Exception ex)
            {
                _etwActive = false;
                _running = false;
                AppLogger.Warn($"ETW ağ izleme başlatılamadı (TCP tablo moduna geçildi): {ex.Message}");
            }
        }
    }

    public void Stop()
    {
        lock (_etwLock)
        {
            _running = false;
            _etwActive = false;
            try { _session?.Stop(); } catch { }
            try { _session?.Dispose(); } catch { }
            _session = null;
            _counters.Clear();
        }
    }

    private void AddBytes(int pid, int down, int up)
    {
        if (pid <= 0) return;
        _counters.AddOrUpdate(pid, (down, up), (_, cur) => (cur.Down + down, cur.Up + up));
    }

    public List<NetworkProcessUsage> SampleSecond()
    {
        var blockedSet = GetOptiCoreBlockedExeNames();
        var pidTraffic = new Dictionary<int, (long Down, long Up)>();

        if (_etwActive)
        {
            foreach (var kv in _counters)
            {
                if (_counters.TryRemove(kv.Key, out var val))
                    pidTraffic[kv.Key] = val;
            }
        }

        // Also gather active TCP PIDs so idle connections & fallback mode work cleanly
        foreach (var tcpPid in GetActiveTcpPids())
        {
            if (!pidTraffic.ContainsKey(tcpPid))
                pidTraffic[tcpPid] = (0, 0);
        }

        var list = new List<NetworkProcessUsage>();
        foreach (var (pid, (down, up)) in pidTraffic)
        {
            if (pid <= 4) continue;
            try
            {
                using var proc = Process.GetProcessById(pid);
                var name = proc.ProcessName;
                var exePath = SafeProcessHelper.TryGetExePath(pid);

                var downKb = Math.Round(down / 1024.0, 1);
                var upKb = Math.Round(up / 1024.0, 1);
                var isProtected = IsProtectedProcess(name, pid);
                var isFlagged = IsFlaggedProcess(name);
                var exeFile = string.IsNullOrEmpty(exePath) ? $"{name}.exe" : Path.GetFileName(exePath);
                var isBlocked = blockedSet.Contains(exeFile);

                if (_etwActive && downKb == 0 && upKb == 0 && !isFlagged && !isBlocked)
                    continue;

                list.Add(new NetworkProcessUsage(
                    pid,
                    name,
                    exePath,
                    downKb,
                    upKb,
                    isFlagged,
                    isBlocked,
                    isProtected,
                    _etwActive));
            }
            catch
            {
                // Process already exited
            }
        }

        return list
            .OrderByDescending(x => x.IsFlaggedBackground)
            .ThenByDescending(x => x.DownloadKbPerSec + x.UploadKbPerSec)
            .ThenBy(x => x.ProcessName)
            .ToList();
    }

    private static bool IsFlaggedProcess(string name)
    {
        if (FlaggedBackgroundProcesses.Contains(name)) return true;
        return name.Contains("updater", StringComparison.OrdinalIgnoreCase)
            || name.Contains("update", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsProtectedProcess(string processName, int pid)
        => SafeProcessHelper.IsProtectedOrAntiCheat(processName, pid) || ProtectedProcessNames.Contains(processName);

    public static void KillProcess(int pid)
    {
        using var proc = Process.GetProcessById(pid);
        if (IsProtectedProcess(proc.ProcessName, pid))
            throw new InvalidOperationException($"Korumalı sistem işlemi sonlandırılamaz: {proc.ProcessName}");
        proc.Kill();
        AppLogger.Info($"İşlem sonlandırıldı: {proc.ProcessName} (PID {pid})");
    }

    public static void BlockProcessOutbound(string exePath, string processName)
    {
        if (IsProtectedProcess(processName, -1))
            throw new InvalidOperationException($"Korumalı sistem işlemi engellenemez: {processName}");

        var exeName = string.IsNullOrEmpty(exePath) ? $"{processName}.exe" : Path.GetFileName(exePath);
        var ruleName = $"OptiCore_Block_{exeName}";
        var progArg = string.IsNullOrEmpty(exePath) ? $"program=\"{exeName}\"" : $"program=\"{exePath}\"";
        var res = ProcessRunner.RunSync("netsh", $"advfirewall firewall add rule name=\"{ruleName}\" dir=out action=block {progArg} enable=yes");
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"Güvenlik duvarı kuralı eklenemedi: {res.StdErr} {res.StdOut}");
        AppLogger.Info($"İnternet çıkışı engellendi: {ruleName}");
    }

    public static void UnblockProcessOutbound(string exeName)
    {
        var ruleName = $"OptiCore_Block_{exeName}";
        ProcessRunner.RunSync("netsh", $"advfirewall firewall delete rule name=\"{ruleName}\"");
        AppLogger.Info($"İnternet engeli kaldırıldı: {ruleName}");
    }

    public static HashSet<string> GetOptiCoreBlockedExeNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", false);
            if (key == null) return set;

            const string marker = "Name=OptiCore_Block_";
            foreach (var valName in key.GetValueNames())
            {
                var ruleStr = key.GetValue(valName)?.ToString();
                if (string.IsNullOrEmpty(ruleStr)) continue;
                var idx = ruleStr.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                var start = idx + marker.Length;
                var end = ruleStr.IndexOf('|', start);
                var exeName = end > start ? ruleStr[start..end] : ruleStr[start..];
                if (!string.IsNullOrWhiteSpace(exeName))
                    set.Add(exeName.Trim());
            }
        }
        catch { }
        return set;
    }

    public static void PauseBackgroundDownloads()
    {
        // DoSvc & BITS
        foreach (var svc in new[] { "DoSvc", "BITS" })
        {
            if (!ServiceHelper.ServiceExists(svc)) continue;
            var orig = ServiceHelper.GetStartMode(svc) ?? 3;
            var running = ServiceHelper.IsRunning(svc);
            BackupStore.EnsureServiceBackup(svc, orig, running, "bg-downloads");
            ServiceHelper.SetStartMode(svc, 4, stopIfDisabled: true);
        }

        // Pause Windows Update for 7 days via UX\Settings
        const string uxPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
        var now = DateTime.UtcNow;
        var expiry = now.AddDays(7);
        var entries = new (string Name, string Value)[]
        {
            ("PauseFeatureUpdatesStartTime", now.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("PauseFeatureUpdatesEndTime", expiry.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("PauseQualityUpdatesStartTime", now.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("PauseQualityUpdatesEndTime", expiry.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("PauseUpdatesStartTime", now.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            ("PauseUpdatesExpiryTime", expiry.ToString("yyyy-MM-ddTHH:mm:ssZ"))
        };
        foreach (var (name, val) in entries)
        {
            BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, uxPath, name, "bg-downloads", "Windows Update duraklatma");
            RegistryHelper.WriteValue(RegistryHive.LocalMachine, uxPath, name, RegistryValueKind.String, val);
        }

        SettingsStore.Update(s => s.BackgroundDownloadsPaused = true);
        AppLogger.Info("Arka plan indirmeleri (DoSvc, BITS, Windows Update 7 gün) durduruldu.");
    }

    public static void ResumeBackgroundDownloads()
    {
        foreach (var svc in new[] { "DoSvc", "BITS" })
        {
            if (!ServiceHelper.ServiceExists(svc)) continue;
            var backup = BackupStore.PopServiceBackup(svc);
            var mode = backup?.OriginalStartMode ?? 3;
            ServiceHelper.SetStartMode(svc, mode, stopIfDisabled: false);
            if (backup?.WasRunning == true) ServiceHelper.StartService(svc);
        }

        const string uxPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
        foreach (var name in new[]
        {
            "PauseFeatureUpdatesStartTime", "PauseFeatureUpdatesEndTime",
            "PauseQualityUpdatesStartTime", "PauseQualityUpdatesEndTime",
            "PauseUpdatesStartTime", "PauseUpdatesExpiryTime"
        })
        {
            BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, uxPath, name);
        }

        SettingsStore.Update(s => s.BackgroundDownloadsPaused = false);
        AppLogger.Info("Arka plan indirme hizmetleri eski haline getirildi.");
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int TableClass,
        uint Reserved = 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint dwState;
        public uint dwLocalAddr;
        public uint dwLocalPort;
        public uint dwRemoteAddr;
        public uint dwRemotePort;
        public uint dwOwningPid;
    }

    private static HashSet<int> GetActiveTcpPids()
    {
        var pids = new HashSet<int>();
        const int AF_INET = 2;
        const int TCP_TABLE_OWNER_PID_ALL = 5;
        int buffSize = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref buffSize, true, AF_INET, TCP_TABLE_OWNER_PID_ALL);
        if (buffSize <= 0) return pids;

        IntPtr tcpTablePtr = Marshal.AllocHGlobal(buffSize);
        try
        {
            if (GetExtendedTcpTable(tcpTablePtr, ref buffSize, true, AF_INET, TCP_TABLE_OWNER_PID_ALL) == 0)
            {
                int rowCount = Marshal.ReadInt32(tcpTablePtr);
                IntPtr rowPtr = IntPtr.Add(tcpTablePtr, 4);
                int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
                for (int i = 0; i < rowCount; i++)
                {
                    var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                    if (row.dwOwningPid > 4) pids.Add((int)row.dwOwningPid);
                    rowPtr = IntPtr.Add(rowPtr, rowSize);
                }
            }
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(tcpTablePtr);
        }
        return pids;
    }

    public void Dispose()
    {
        Stop();
    }
}
