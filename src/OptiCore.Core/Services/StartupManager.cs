using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record StartupEntry(
    string Name,
    string Command,
    string Location,
    RegistryHive Hive,
    string ApprovedSubKey,
    bool IsEnabled,
    bool IsFolderEntry);

public static class StartupManager
{
    public static List<StartupEntry> GetStartupEntries()
    {
        var list = new List<StartupEntry>();

        ReadRunKey(list, RegistryHive.CurrentUser,
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            "Kullanıcı (HKCU Run)");

        ReadRunKey(list, RegistryHive.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            "Sistem (HKLM Run)");

        ReadRunKey(list, RegistryHive.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
            "Sistem 32-bit (HKLM Run32)");

        ReadStartupFolder(list,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            RegistryHive.CurrentUser,
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            "Başlangıç Klasörü (Kullanıcı)");

        ReadStartupFolder(list,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            RegistryHive.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            "Başlangıç Klasörü (Ortak)");

        return list;
    }

    private static void ReadRunKey(
        List<StartupEntry> list,
        RegistryHive hive,
        string runSubKey,
        string approvedSubKey,
        string locationLabel)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var runKey = baseKey.OpenSubKey(runSubKey, false);
            if (runKey == null) return;

            using var approvedKey = baseKey.OpenSubKey(approvedSubKey, false);
            foreach (var name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = runKey.GetValue(name)?.ToString() ?? "";
                var enabled = IsApprovedEnabled(approvedKey?.GetValue(name) as byte[]);
                list.Add(new StartupEntry(name, cmd, locationLabel, hive, approvedSubKey, enabled, false));
            }
        }
        catch { }
    }

    private static void ReadStartupFolder(
        List<StartupEntry> list,
        string folderPath,
        RegistryHive hive,
        string approvedSubKey,
        string locationLabel)
    {
        try
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var approvedKey = baseKey.OpenSubKey(approvedSubKey, false);

            foreach (var file in Directory.GetFiles(folderPath))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var enabled = IsApprovedEnabled(approvedKey?.GetValue(name) as byte[]);
                list.Add(new StartupEntry(name, file, locationLabel, hive, approvedSubKey, enabled, true));
            }
        }
        catch { }
    }

    private static bool IsApprovedEnabled(byte[]? data)
    {
        if (data == null || data.Length == 0) return true;
        // First byte: 0x02 (or even) = enabled, 0x03 (or odd) = disabled in Task Manager
        return data[0] % 2 == 0;
    }

    public static void SetEnabled(StartupEntry entry, bool enabled)
    {
        using var baseKey = RegistryKey.OpenBaseKey(entry.Hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(entry.ApprovedSubKey, writable: true)
            ?? throw new InvalidOperationException("StartupApproved anahtarı açılamadı.");

        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            var ft = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
            Array.Copy(ft, 0, bytes, 4, 8);
        }

        key.SetValue(entry.Name, bytes, RegistryValueKind.Binary);
        AppLogger.Info($"Başlangıç öğesi {(enabled ? "etkinleştirildi" : "devre dışı bırakıldı")}: {entry.Name}");
    }
}
