using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace OptiCore.Core.Infrastructure;

public static class SafeProcessHelper
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "explorer", "audiodg", "OptiCore"
    };

    private static readonly HashSet<string> AntivirusProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "MpDefenderCoreService"
    };

    private static readonly HashSet<string> AntiCheatProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "vgc", "vgtray", "RiotClientServices", "RiotClientUx", "RiotClientUxRender",
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_EOS_Setup",
        "BEService", "BEDaisy",
        "FACEITClient", "faceitservice",
        "PnkBstrA", "PnkBstrB",
        "EABackgroundService", "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher",
        "SGuard64", "SGuardSvc64", "GameGuard", "xhunter1"
    };

    private static readonly HashSet<string> GameEngineOrDevProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "UnrealEditor", "UnrealEditor-Win64-DebugGame", "Unity",
        "ShaderCompileWorker", "UnrealBuildTool",
        "devenv", "MSBuild", "cl", "link", "rider64", "Code"
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static string TryGetExePath(int pid)
    {
        if (pid <= 4) return "";
        IntPtr hProc = IntPtr.Zero;
        try
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            var sb = new StringBuilder(512);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(hProc, 0, sb, ref size) ? sb.ToString() : "";
        }
        catch
        {
            return "";
        }
        finally
        {
            if (hProc != IntPtr.Zero) CloseHandle(hProc);
        }
    }

    public static int GetForegroundPid()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return (int)pid;
        }
        catch
        {
            return 0;
        }
    }

    public static bool IsProtectedOrAntiCheat(string processName, int pid)
    {
        if (pid == Environment.ProcessId || pid <= 4) return true;
        return CriticalSystemProcesses.Contains(processName)
            || AntivirusProcesses.Contains(processName)
            || AntiCheatProcesses.Contains(processName);
    }

    public static bool IsGameEngineOrDevTool(string processName)
        => GameEngineOrDevProcesses.Contains(processName);

    public static bool IsAnyAntiCheatRunning()
    {
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (AntiCheatProcesses.Contains(proc.ProcessName))
                    return true;
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
        return false;
    }
}
