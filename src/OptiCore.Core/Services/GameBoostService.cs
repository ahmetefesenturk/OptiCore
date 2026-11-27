using System;
using System.Diagnostics;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record PreGamePrepResult(
    MemoryCleanResult Memory,
    bool DownloadsPaused,
    bool DnsFlushed,
    int ClosedCustomAppsCount = 0);

public static class GameBoostService
{
    public static PreGamePrepResult PrepareForGaming()
    {
        // Only purge Standby memory so running games/anti-cheats are never touched via process handles.
        var mem = MemoryCleaner.Clean(standbyOnly: true);

        bool downloadsPaused = false;
        try
        {
            NetworkMonitor.PauseBackgroundDownloads();
            downloadsPaused = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Arka plan indirmeleri durdurulamadı: {ex.Message}");
        }

        bool dnsFlushed = false;
        try
        {
            var res = ProcessRunner.RunSync("ipconfig", "/flushdns", 8000);
            dnsFlushed = res.ExitCode == 0;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"DNS önbelleği temizlenemedi: {ex.Message}");
        }

        int closedCount = CloseConfiguredBackgroundApps();

        AppLogger.Info($"Oyun öncesi hazırlık tamamlandı (Standby RAM: {mem.FreedMb:F0} MB, İndirme Durdurma: {downloadsPaused}, DNS Temizliği: {dnsFlushed}, Kapatılan Uygulama: {closedCount}).");
        return new PreGamePrepResult(mem, downloadsPaused, dnsFlushed, closedCount);
    }

    private static int CloseConfiguredBackgroundApps()
    {
        int closed = 0;
        var names = SettingsStore.Load().PreGameCloseProcessNames;
        if (names.Count == 0) return 0;

        foreach (var raw in names)
        {
            var procName = raw.Trim();
            if (procName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                procName = procName[..^4];
            if (string.IsNullOrWhiteSpace(procName)) continue;

            try
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        if (NetworkMonitor.IsProtectedProcess(p.ProcessName, p.Id))
                            continue;
                        if (p.CloseMainWindow())
                        {
                            if (!p.WaitForExit(1500))
                                p.Kill(entireProcessTree: true);
                        }
                        else
                        {
                            p.Kill(entireProcessTree: true);
                        }
                        closed++;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
        return closed;
    }
}
