using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace OptiCore.Core.Infrastructure;

public sealed class RegistryBackupItem
{
    public string KeyId { get; set; } = "";
    public string Hive { get; set; } = "";
    public string SubKey { get; set; } = "";
    public string ValueName { get; set; } = "";
    public bool Existed { get; set; }
    public string ValueKind { get; set; } = "";
    public string? SerializedValue { get; set; }
    public string TweakId { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; }
}

public sealed class ServiceBackupItem
{
    public string ServiceName { get; set; } = "";
    public int OriginalStartMode { get; set; }
    public bool WasRunning { get; set; }
    public string TweakId { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; }
}

public sealed class CustomBackupItem
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string TweakId { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CapturedAtUtc { get; set; }
}

public sealed class BackupDatabase
{
    public Dictionary<string, RegistryBackupItem> RegistryItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ServiceBackupItem> ServiceItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CustomBackupItem> CustomItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record BackupSummaryRow(
    string Kind,
    string Target,
    string OriginalState,
    string TweakId,
    DateTime CapturedAtLocal,
    string BackupKey = "");

public static class BackupStore
{
    private static readonly object SyncLock = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static BackupDatabase LoadUnsafe()
    {
        try
        {
            if (File.Exists(AppPaths.BackupFile))
            {
                var json = File.ReadAllText(AppPaths.BackupFile);
                return JsonSerializer.Deserialize<BackupDatabase>(json, JsonOpts) ?? new BackupDatabase();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Yedek dosyası okunamadı, yeni oluşturuluyor: {ex.Message}");
        }
        return new BackupDatabase();
    }

    private static void SaveUnsafe(BackupDatabase db)
    {
        var json = JsonSerializer.Serialize(db, JsonOpts);
        AtomicFile.WriteAllText(AppPaths.BackupFile, json);
    }

    public static string MakeRegKeyId(RegistryHive hive, string subKey, string valueName)
        => $"{hive}\\{subKey}::{valueName}";

    public static void EnsureRegistryBackup(RegistryHive hive, string subKey, string valueName, string tweakId, string description)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            var id = MakeRegKeyId(hive, subKey, valueName);
            if (db.RegistryItems.ContainsKey(id))
                return;

            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(subKey, writable: false);
            var exists = false;
            string kindStr = "";
            string? serialized = null;

            if (key != null)
            {
                var val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (val != null)
                {
                    exists = true;
                    var kind = key.GetValueKind(valueName);
                    kindStr = kind.ToString();
                    serialized = SerializeRegistryValue(kind, val);
                }
            }

            db.RegistryItems[id] = new RegistryBackupItem
            {
                KeyId = id,
                Hive = hive.ToString(),
                SubKey = subKey,
                ValueName = valueName,
                Existed = exists,
                ValueKind = kindStr,
                SerializedValue = serialized,
                TweakId = tweakId,
                Description = description,
                CapturedAtUtc = DateTime.UtcNow
            };
            SaveUnsafe(db);
        }
    }

    public static bool RestoreRegistryBackup(RegistryHive hive, string subKey, string valueName)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            var id = MakeRegKeyId(hive, subKey, valueName);
            if (!db.RegistryItems.TryGetValue(id, out var item))
                return false;

            ApplyBackupItem(item);
            db.RegistryItems.Remove(id);
            SaveUnsafe(db);
            return true;
        }
    }

    public static void EnsureServiceBackup(string serviceName, int startMode, bool wasRunning, string tweakId)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            if (db.ServiceItems.ContainsKey(serviceName))
                return;

            db.ServiceItems[serviceName] = new ServiceBackupItem
            {
                ServiceName = serviceName,
                OriginalStartMode = startMode,
                WasRunning = wasRunning,
                TweakId = tweakId,
                CapturedAtUtc = DateTime.UtcNow
            };
            SaveUnsafe(db);
        }
    }

    public static ServiceBackupItem? PopServiceBackup(string serviceName)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            if (!db.ServiceItems.TryGetValue(serviceName, out var item))
                return null;
            db.ServiceItems.Remove(serviceName);
            SaveUnsafe(db);
            return item;
        }
    }

    public static void EnsureCustomBackup(string key, string value, string tweakId, string description)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            if (db.CustomItems.ContainsKey(key))
                return;

            db.CustomItems[key] = new CustomBackupItem
            {
                Key = key,
                Value = value,
                TweakId = tweakId,
                Description = description,
                CapturedAtUtc = DateTime.UtcNow
            };
            SaveUnsafe(db);
        }
    }

    public static string? GetCustomBackup(string key)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            return db.CustomItems.TryGetValue(key, out var item) ? item.Value : null;
        }
    }

    public static string? PopCustomBackup(string key)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            if (!db.CustomItems.TryGetValue(key, out var item))
                return null;
            db.CustomItems.Remove(key);
            SaveUnsafe(db);
            return item.Value;
        }
    }

    public static bool HasBackupForTweak(string tweakId)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            return db.RegistryItems.Values.Any(r => string.Equals(r.TweakId, tweakId, StringComparison.OrdinalIgnoreCase))
                || db.ServiceItems.Values.Any(s => string.Equals(s.TweakId, tweakId, StringComparison.OrdinalIgnoreCase))
                || db.CustomItems.Values.Any(c => string.Equals(c.TweakId, tweakId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static List<BackupSummaryRow> GetAllBackups()
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            var list = new List<BackupSummaryRow>();
            foreach (var r in db.RegistryItems.Values)
            {
                var orig = r.Existed ? $"{r.ValueKind}: {r.SerializedValue}" : "(Önceden yoktu - silinecek)";
                list.Add(new BackupSummaryRow("Kayıt Defteri", $"{r.Hive}\\{r.SubKey}\\{r.ValueName}", orig, r.TweakId, r.CapturedAtUtc.ToLocalTime(), r.KeyId));
            }
            foreach (var s in db.ServiceItems.Values)
            {
                list.Add(new BackupSummaryRow("Hizmet", s.ServiceName, $"Start={s.OriginalStartMode}, Çalışıyor={s.WasRunning}", s.TweakId, s.CapturedAtUtc.ToLocalTime(), s.ServiceName));
            }
            foreach (var c in db.CustomItems.Values)
            {
                list.Add(new BackupSummaryRow("Sistem Ayarı", c.Description, c.Value, c.TweakId, c.CapturedAtUtc.ToLocalTime(), c.Key));
            }
            return list.OrderByDescending(b => b.CapturedAtLocal).ToList();
        }
    }

    public static List<BackupSummaryRow> GetBackupsForTweak(string tweakId)
    {
        if (string.IsNullOrWhiteSpace(tweakId)) return new List<BackupSummaryRow>();
        return GetAllBackups()
            .Where(b => string.Equals(b.TweakId, tweakId, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static void RemoveBackupRow(BackupSummaryRow row)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            bool removed = row.Kind switch
            {
                "Kayıt Defteri" => db.RegistryItems.Remove(row.BackupKey),
                "Hizmet" => db.ServiceItems.Remove(row.BackupKey),
                _ => db.CustomItems.Remove(row.BackupKey)
            };
            if (removed)
                SaveUnsafe(db);
        }
    }

    public static bool RestoreSingleBackupRow(BackupSummaryRow row)
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            if (row.Kind == "Kayıt Defteri" && db.RegistryItems.TryGetValue(row.BackupKey, out var regItem))
            {
                ApplyBackupItem(regItem);
                db.RegistryItems.Remove(row.BackupKey);
                SaveUnsafe(db);
                return true;
            }
            if (row.Kind == "Hizmet" && db.ServiceItems.TryGetValue(row.BackupKey, out var svcItem))
            {
                Tweaks.ServiceHelper.SetStartMode(svcItem.ServiceName, svcItem.OriginalStartMode, stopIfDisabled: false);
                if (svcItem.WasRunning)
                    Tweaks.ServiceHelper.StartService(svcItem.ServiceName);
                db.ServiceItems.Remove(row.BackupKey);
                SaveUnsafe(db);
                return true;
            }
            if (db.CustomItems.Remove(row.BackupKey))
            {
                SaveUnsafe(db);
                return true;
            }
            return false;
        }
    }

    public static (string TweakId, DateTime CapturedAtUtc)? GetMostRecentBackupChange()
    {
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            var candidates = db.RegistryItems.Values.Select(r => (r.TweakId, r.CapturedAtUtc))
                .Concat(db.ServiceItems.Values.Select(s => (s.TweakId, s.CapturedAtUtc)))
                .Concat(db.CustomItems.Values.Select(c => (c.TweakId, c.CapturedAtUtc)))
                .Where(x => !string.IsNullOrWhiteSpace(x.TweakId))
                .OrderByDescending(x => x.CapturedAtUtc)
                .ToList();
            return candidates.Count > 0 ? candidates[0] : null;
        }
    }

    public static List<string> GetRecentTweakIds(TimeSpan withinWindow)
    {
        var cutoff = DateTime.UtcNow - withinWindow;
        lock (SyncLock)
        {
            var db = LoadUnsafe();
            return db.RegistryItems.Values.Select(r => (r.TweakId, r.CapturedAtUtc))
                .Concat(db.ServiceItems.Values.Select(s => (s.TweakId, s.CapturedAtUtc)))
                .Concat(db.CustomItems.Values.Select(c => (c.TweakId, c.CapturedAtUtc)))
                .Where(x => !string.IsNullOrWhiteSpace(x.TweakId) && x.CapturedAtUtc >= cutoff)
                .OrderByDescending(x => x.CapturedAtUtc)
                .Select(x => x.TweakId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public static void ExportBackupJson(string destPath)
    {
        lock (SyncLock)
        {
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            if (File.Exists(AppPaths.BackupFile))
            {
                File.Copy(AppPaths.BackupFile, destPath, overwrite: true);
            }
            else
            {
                File.WriteAllText(destPath, JsonSerializer.Serialize(new BackupDatabase(), JsonOpts));
            }
        }
    }

    public static void ApplyBackupItem(RegistryBackupItem item)
    {
        if (!Enum.TryParse<RegistryHive>(item.Hive, out var hive))
            return;
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        if (!item.Existed)
        {
            using var key = baseKey.OpenSubKey(item.SubKey, writable: true);
            key?.DeleteValue(item.ValueName, throwOnMissingValue: false);
            return;
        }

        using var writeKey = baseKey.CreateSubKey(item.SubKey, writable: true);
        if (writeKey == null) return;
        if (!Enum.TryParse<RegistryValueKind>(item.ValueKind, out var kind))
            kind = RegistryValueKind.String;
        var deserialized = DeserializeRegistryValue(kind, item.SerializedValue);
        if (deserialized != null)
            writeKey.SetValue(item.ValueName, deserialized, kind);
    }

    private static string SerializeRegistryValue(RegistryValueKind kind, object val)
    {
        return kind switch
        {
            RegistryValueKind.Binary => Convert.ToBase64String((byte[])val),
            RegistryValueKind.MultiString => JsonSerializer.Serialize((string[])val),
            RegistryValueKind.DWord => Convert.ToInt32(val, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(val, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            _ => val.ToString() ?? ""
        };
    }

    private static object? DeserializeRegistryValue(RegistryValueKind kind, string? serialized)
    {
        serialized ??= "";
        return kind switch
        {
            RegistryValueKind.Binary => Convert.FromBase64String(serialized),
            RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(serialized) ?? Array.Empty<string>(),
            RegistryValueKind.DWord => int.Parse(serialized, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(serialized, CultureInfo.InvariantCulture),
            _ => serialized
        };
    }
}
