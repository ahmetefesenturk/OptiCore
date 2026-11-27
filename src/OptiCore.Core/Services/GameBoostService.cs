using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record GameBoostResult(
    MemoryCleanResult Memory,
    int DetectedGamesCount,
    List<string> DetectedNames);

public static class GameBoostService
{
    private static readonly object SyncLock = new();
    private static readonly HashSet<int> SeenGamePids = new();

    public static bool IsSessionActive { get; private set; }

    public static GameBoostResult StartSession(IEnumerable<string> myGameExes)
    {
        // Only purge Standby memory so running games/anti-cheats are never touched via process handles.
        var mem = MemoryCleaner.Clean(standbyOnly: true);
        NetworkMonitor.PauseBackgroundDownloads();
        TimerResolutionService.EnableHighPrecision();

        var detectedNames = DetectMatchingGames(myGameExes, cleanStandbyOnNewMatch: false);
        IsSessionActive = true;
        AppLogger.Info($"Oyun oturumu başlatıldı (Standby RAM + 0.5ms zamanlayıcı + indirme duraklatma). Algılanan oyun sayısı: {detectedNames.Count}");
        return new GameBoostResult(mem, detectedNames.Count, detectedNames);
    }

    public static void EndSession()
    {
        lock (SyncLock)
        {
            SeenGamePids.Clear();
        }

        TimerResolutionService.DisableHighPrecision();
        NetworkMonitor.ResumeBackgroundDownloads();
        IsSessionActive = false;
        AppLogger.Info("Oyun oturumu sonlandırıldı; arka plan indirme ve zamanlayıcı ayarları normale döndürüldü.");
    }

    public static List<string> AutoBoostCheck(IEnumerable<string> myGameExes)
    {
        lock (SyncLock)
        {
            foreach (var pid in SeenGamePids.ToList())
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    if (p.HasExited) SeenGamePids.Remove(pid);
                }
                catch
                {
                    SeenGamePids.Remove(pid);
                }
            }
        }

        return DetectMatchingGames(myGameExes, cleanStandbyOnNewMatch: true);
    }

    private static List<string> DetectMatchingGames(IEnumerable<string> myGameExes, bool cleanStandbyOnNewMatch)
    {
        var gameList = myGameExes
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();
        if (gameList.Count == 0) return new List<string>();

        var fullPaths = new HashSet<string>(gameList, StringComparer.OrdinalIgnoreCase);
        var procNames = new HashSet<string>(
            gameList.Select(p => Path.GetFileNameWithoutExtension(p)),
            StringComparer.OrdinalIgnoreCase);

        var newlyDetected = new List<string>();
        bool ramCleaned = false;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (SafeProcessHelper.IsProtectedOrAntiCheat(proc.ProcessName, proc.Id))
                    continue;

                bool matched = procNames.Contains(proc.ProcessName);
                if (!matched)
                {
                    var exe = SafeProcessHelper.TryGetExePath(proc.Id);
                    if (!string.IsNullOrEmpty(exe) && fullPaths.Contains(exe))
                        matched = true;
                }

                if (!matched) continue;

                lock (SyncLock)
                {
                    if (SeenGamePids.Contains(proc.Id)) continue;
                    if (cleanStandbyOnNewMatch && !ramCleaned)
                    {
                        MemoryCleaner.Clean(standbyOnly: true);
                        ramCleaned = true;
                    }
                    SeenGamePids.Add(proc.Id);
                    newlyDetected.Add(proc.ProcessName);
                    AppLogger.Info($"Kayıtlı oyun algılandı (güvenli Standby RAM temizliği): {proc.ProcessName} (PID {proc.Id})");
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }

        return newlyDetected;
    }
}
