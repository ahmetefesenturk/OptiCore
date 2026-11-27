using System;
using System.Runtime.InteropServices;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public static class TimerResolutionService
{
    private const uint TargetHalfMs = 5000; // 0.5 ms in 100-ns units
    private static readonly object SyncLock = new();

    [DllImport("ntdll.dll")]
    private static extern int NtQueryTimerResolution(out uint minimumResolution, out uint maximumResolution, out uint currentResolution);

    [DllImport("ntdll.dll")]
    private static extern int NtSetTimerResolution(uint desiredResolution, [MarshalAs(UnmanagedType.Bool)] bool setResolution, out uint currentResolution);

    public static bool IsActive { get; private set; }

    public static double GetCurrentResolutionMs()
    {
        try
        {
            if (NtQueryTimerResolution(out _, out _, out var cur) == 0)
                return Math.Round(cur / 10000.0, 2);
        }
        catch { }
        return 15.6;
    }

    public static double EnableHighPrecision()
    {
        lock (SyncLock)
        {
            try
            {
                if (NtSetTimerResolution(TargetHalfMs, true, out var current) == 0)
                {
                    IsActive = true;
                    var ms = Math.Round(current / 10000.0, 2);
                    AppLogger.Info($"Yüksek hassasiyetli zamanlayıcı açıldı: {ms} ms");
                    return ms;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Zamanlayıcı çözünürlüğü ayarlanamadı: {ex.Message}");
            }
            return GetCurrentResolutionMs();
        }
    }

    public static void DisableHighPrecision()
    {
        lock (SyncLock)
        {
            if (!IsActive) return;
            try
            {
                NtSetTimerResolution(TargetHalfMs, false, out _);
                IsActive = false;
                AppLogger.Info("Yüksek hassasiyetli zamanlayıcı serbest bırakıldı.");
            }
            catch { }
        }
    }
}
