using System;
using Microsoft.Win32;

namespace OptiCore.Core.Infrastructure;

public static class RestorePointService
{
    private static bool _createdThisSession;
    private static readonly object SyncLock = new();

    public static bool EnsureSessionRestorePoint(out string message)
    {
        lock (SyncLock)
        {
            if (_createdThisSession)
            {
                message = "Bu oturumda sistem geri yükleme noktası zaten oluşturuldu.";
                return true;
            }

            var ok = CreateRestorePoint(out message);
            if (ok) _createdThisSession = true;
            return ok;
        }
    }

    public static bool CreateRestorePoint(out string message)
    {
        try
        {
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = baseKey.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", writable: true))
            {
                key?.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
            }

            var script = @"
$ErrorActionPreference = 'Stop'
Enable-ComputerRestore -Drive 'C:\'
Checkpoint-Computer -Description 'OptiCore' -RestorePointType 'MODIFY_SETTINGS'
";
            var res = ProcessRunner.RunPowerShellSync(script, timeoutMs: 90000);
            if (res.ExitCode == 0)
            {
                AppLogger.Info("Sistem geri yükleme noktası başarıyla oluşturuldu (OptiCore).");
                message = "Sistem geri yükleme noktası oluşturuldu.";
                _createdThisSession = true;
                return true;
            }

            var err = string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr;
            AppLogger.Warn($"Geri yükleme noktası oluşturulamadı (devam ediliyor): {err.Trim()}");
            message = $"Geri yükleme noktası oluşturulamadı: {err.Trim()}";
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Geri yükleme noktası hatası (devam ediliyor): {ex.Message}");
            message = $"Geri yükleme noktası oluşturulamadı: {ex.Message}";
            return false;
        }
    }
}
