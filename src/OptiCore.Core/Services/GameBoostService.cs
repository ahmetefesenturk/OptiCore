using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record PreGamePrepResult(
    MemoryCleanResult Memory,
    bool DownloadsPaused,
    bool DnsFlushed);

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
        catch (System.Exception ex)
        {
            AppLogger.Warn($"Arka plan indirmeleri durdurulamadı: {ex.Message}");
        }

        bool dnsFlushed = false;
        try
        {
            var res = ProcessRunner.RunSync("ipconfig", "/flushdns", 8000);
            dnsFlushed = res.ExitCode == 0;
        }
        catch (System.Exception ex)
        {
            AppLogger.Warn($"DNS önbelleği temizlenemedi: {ex.Message}");
        }

        AppLogger.Info($"Oyun öncesi hazırlık tamamlandı (Standby RAM: {mem.FreedMb:F0} MB, İndirme Durdurma: {downloadsPaused}, DNS Temizliği: {dnsFlushed}).");
        return new PreGamePrepResult(mem, downloadsPaused, dnsFlushed);
    }
}
