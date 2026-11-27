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
    bool IsFolderEntry,
    bool IsScheduledTask = false,
    string TaskPath = "");

public static class StartupManager
{
    private static readonly string[] ProtectedTaskTokens =
    {
        "Windows Defender", "Vanguard", "vgk", "vgc", "EasyAntiCheat", "BattlEye",
        "FACEIT", "OptiCore", @"System32\svchost", "OneDrive", "TextServicesFramework"
    };

    internal static bool IsProtectedScheduledTask(string taskPath, string command)
    {
        if (string.IsNullOrWhiteSpace(taskPath)) return true;
        if (taskPath.StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase))
            return true;
        var combined = $"{taskPath} {command}";
        foreach (var token in ProtectedTaskTokens)
        {
            if (combined.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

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

        ReadScheduledStartupTasks(list);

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
        if (entry.IsScheduledTask)
        {
            if (IsProtectedScheduledTask(entry.TaskPath, entry.Command))
                throw new InvalidOperationException("Bu zamanlanmış görev sistem veya anti-cheat koruması altındadır.");

            BackupStore.EnsureCustomBackup(
                $"startup-task::{entry.TaskPath}",
                entry.IsEnabled ? "enabled" : "disabled",
                "startup-task",
                $"Zamanlı Görev: {entry.Name}");

            var action = enabled ? "/ENABLE" : "/DISABLE";
            var res = ProcessRunner.RunSync("schtasks", $"/Change /TN \"{entry.TaskPath}\" {action}", 8000);
            if (res.ExitCode != 0)
                throw new InvalidOperationException($"Görev durumu değiştirilemedi: {res.StdOut.Trim()} {res.StdErr.Trim()}");

            AppLogger.Info($"Zamanlı başlangıç görevi {(enabled ? "etkinleştirildi" : "devre dışı bırakıldı")}: {entry.TaskPath}");
            return;
        }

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

    private static void ReadScheduledStartupTasks(List<StartupEntry> list)
    {
        try
        {
            var schedType = Type.GetTypeFromProgID("Schedule.Service");
            if (schedType == null) return;

            dynamic svc = Activator.CreateInstance(schedType)!;
            svc.Connect();
            var root = svc.GetFolder(@"\");
            TraverseTaskFolder(root, list);
        }
        catch { }
    }

    private static void TraverseTaskFolder(dynamic folder, List<StartupEntry> list)
    {
        try
        {
            string folderPath = folder.Path ?? @"\";
            if (folderPath.StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase))
                return;

            var tasks = folder.GetTasks(0);
            foreach (dynamic task in tasks)
            {
                try
                {
                    string taskPath = task.Path ?? "";
                    string taskName = task.Name ?? "";
                    var def = task.Definition;

                    bool hasStartupTrigger = false;
                    foreach (dynamic trigger in def.Triggers)
                    {
                        int tType = Convert.ToInt32(trigger.Type);
                        // 8 = Boot, 9 = Logon
                        if (tType == 8 || tType == 9)
                        {
                            hasStartupTrigger = true;
                            break;
                        }
                    }
                    if (!hasStartupTrigger) continue;

                    string cmd = "";
                    foreach (dynamic act in def.Actions)
                    {
                        try
                        {
                            int aType = Convert.ToInt32(act.Type);
                            if (aType == 0) // Execute action
                            {
                                string p = act.Path?.ToString() ?? "";
                                string a = act.Arguments?.ToString() ?? "";
                                cmd = string.IsNullOrWhiteSpace(a) ? p : $"{p} {a}";
                                break;
                            }
                        }
                        catch { }
                    }

                    if (IsProtectedScheduledTask(taskPath, cmd))
                        continue;

                    bool isEnabled = Convert.ToBoolean(task.Enabled);
                    list.Add(new StartupEntry(
                        taskName,
                        string.IsNullOrWhiteSpace(cmd) ? taskPath : cmd,
                        CoreLocalization.Pick("Görev Zamanlayıcı", "Task Scheduler"),
                        RegistryHive.LocalMachine,
                        "",
                        isEnabled,
                        IsFolderEntry: false,
                        IsScheduledTask: true,
                        TaskPath: taskPath));
                }
                catch { }
            }

            var subFolders = folder.GetFolders(0);
            foreach (dynamic sub in subFolders)
                TraverseTaskFolder(sub, list);
        }
        catch { }
    }
}
