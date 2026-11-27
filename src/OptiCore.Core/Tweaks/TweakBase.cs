using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

public static class RegistryHelper
{
    public static object? ReadValue(RegistryHive hive, string subKey, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch
        {
            return null;
        }
    }

    public static void WriteValue(RegistryHive hive, string subKey, string valueName, RegistryValueKind kind, object value)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(subKey, writable: true)
            ?? throw new InvalidOperationException($"Kayıt defteri anahtarı açılamadı: {hive}\\{subKey}");
        key.SetValue(valueName, value, kind);
    }

    public static bool ValuesMatch(object? current, object desired, RegistryValueKind kind)
    {
        if (current == null) return false;
        return kind switch
        {
            RegistryValueKind.DWord => TryToInt(current, out var ci) && TryToInt(desired, out var di) && ci == di,
            RegistryValueKind.QWord => TryToLong(current, out var cl) && TryToLong(desired, out var dl) && cl == dl,
            RegistryValueKind.String or RegistryValueKind.ExpandString =>
                string.Equals(current.ToString(), desired.ToString(), StringComparison.OrdinalIgnoreCase),
            RegistryValueKind.Binary when current is byte[] cb && desired is byte[] db => cb.SequenceEqual(db),
            _ => Equals(current, desired)
        };
    }

    private static bool TryToInt(object v, out int result)
    {
        try
        {
            result = Convert.ToInt32(v, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            result = 0;
            return false;
        }
    }

    private static bool TryToLong(object v, out long result)
    {
        try
        {
            result = Convert.ToInt64(v, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            result = 0;
            return false;
        }
    }
}

public static class ServiceHelper
{
    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "AudioSrv", "Audiosrv", "AudioEndpointBuilder",
        "WinDefend", "WdNisSvc", "Sense",
        "mpssvc", "BFE",
        "Dhcp", "Dnscache", "NlaSvc", "netprofm", "nsi",
        "wuauserv", "NVDisplay.ContainerLocalSystem"
    };

    internal static bool IsProtectedService(string serviceName) => ProtectedServices.Contains(serviceName);

    public static bool ServiceExists(string serviceName)
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", false);
        return key != null;
    }

    public static int? GetStartMode(string serviceName)
    {
        var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start");
        return val == null ? null : Convert.ToInt32(val, CultureInfo.InvariantCulture);
    }

    public static bool IsRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending;
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartMode(string serviceName, int startMode, bool stopIfDisabled)
    {
        if (startMode == 4 && ProtectedServices.Contains(serviceName))
            throw new InvalidOperationException($"Korumalı sistem hizmeti devre dışı bırakılamaz: {serviceName}");

        var modeStr = startMode switch
        {
            2 => "auto",
            3 => "demand",
            4 => "disabled",
            _ => "demand"
        };
        var res = ProcessRunner.RunSync("sc.exe", $"config \"{serviceName}\" start= {modeStr}", 15000);
        if (res.ExitCode != 0)
        {
            // Fallback directly via registry
            RegistryHelper.WriteValue(RegistryHive.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start", RegistryValueKind.DWord, startMode);
        }

        if (stopIfDisabled && startMode == 4)
        {
            StopService(serviceName);
        }
    }

    public static void StopService(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            }
        }
        catch
        {
            ProcessRunner.RunSync("net", $"stop \"{serviceName}\"", 10000);
        }
    }

    public static void StartService(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            if (sc.Status == ServiceControllerStatus.Stopped)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }
        catch
        {
            ProcessRunner.RunSync("net", $"start \"{serviceName}\"", 10000);
        }
    }
}

public sealed class RegistryTweak : ITweak
{
    private readonly Func<SystemProfile, bool>? _applicable;
    private readonly List<RegistryEntrySpec> _entries;

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public TweakCategory Category { get; }
    public TweakRisk Risk { get; }
    public bool RequiresReboot { get; }
    public string? WarningNote { get; }

    public RegistryTweak(
        string id,
        string title,
        string description,
        TweakCategory category,
        TweakRisk risk,
        bool requiresReboot,
        IEnumerable<RegistryEntrySpec> entries,
        Func<SystemProfile, bool>? applicable = null,
        string? warningNote = null)
    {
        Id = id;
        Title = title;
        Description = description;
        Category = category;
        Risk = risk;
        RequiresReboot = requiresReboot;
        _entries = entries.ToList();
        _applicable = applicable;
        WarningNote = warningNote;
    }

    public bool Applicable(SystemProfile profile) => _applicable?.Invoke(profile) ?? true;

    public TweakState GetState()
    {
        try
        {
            var allMatch = true;
            foreach (var e in _entries)
            {
                var current = RegistryHelper.ReadValue(e.Hive, e.SubKey, e.ValueName);
                if (!RegistryHelper.ValuesMatch(current, e.DesiredValue, e.Kind))
                {
                    allMatch = false;
                    break;
                }
            }
            return allMatch ? TweakState.Applied : TweakState.NotApplied;
        }
        catch
        {
            return TweakState.Unknown;
        }
    }

    public void Apply()
    {
        foreach (var e in _entries)
        {
            BackupStore.EnsureRegistryBackup(e.Hive, e.SubKey, e.ValueName, Id, Title);
            RegistryHelper.WriteValue(e.Hive, e.SubKey, e.ValueName, e.Kind, e.DesiredValue);
        }
        if (RequiresReboot)
            SettingsStore.Update(s => s.PendingReboot = true);
        AppLogger.Info($"Ayar uygulandı: {Title} ({Id})");
    }

    public void Revert()
    {
        foreach (var e in _entries)
        {
            if (!BackupStore.RestoreRegistryBackup(e.Hive, e.SubKey, e.ValueName))
            {
                // No backup recorded: best-effort delete if it looks like an optional override
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(e.Hive, RegistryView.Registry64);
                    using var key = baseKey.OpenSubKey(e.SubKey, writable: true);
                    key?.DeleteValue(e.ValueName, throwOnMissingValue: false);
                }
                catch { }
            }
        }
        AppLogger.Info($"Ayar geri alındı: {Title} ({Id})");
    }
}

public sealed class ServiceTweak : ITweak
{
    private readonly string _serviceName;
    private readonly int _desiredStartMode;
    private readonly int _defaultRevertStartMode;
    private readonly Func<SystemProfile, bool>? _applicable;

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public TweakCategory Category { get; }
    public TweakRisk Risk { get; }
    public bool RequiresReboot { get; }
    public string? WarningNote { get; }
    internal string ServiceName => _serviceName;

    public ServiceTweak(
        string id,
        string title,
        string description,
        TweakCategory category,
        TweakRisk risk,
        string serviceName,
        int desiredStartMode = 4,
        int defaultRevertStartMode = 3,
        bool requiresReboot = false,
        Func<SystemProfile, bool>? applicable = null,
        string? warningNote = null)
    {
        Id = id;
        Title = title;
        Description = description;
        Category = category;
        Risk = risk;
        _serviceName = serviceName;
        _desiredStartMode = desiredStartMode;
        _defaultRevertStartMode = defaultRevertStartMode;
        RequiresReboot = requiresReboot;
        _applicable = applicable;
        WarningNote = warningNote;
    }

    public bool Applicable(SystemProfile profile)
        => ServiceHelper.ServiceExists(_serviceName) && (_applicable?.Invoke(profile) ?? true);

    public TweakState GetState()
    {
        if (!ServiceHelper.ServiceExists(_serviceName)) return TweakState.Unknown;
        var mode = ServiceHelper.GetStartMode(_serviceName);
        if (mode == null) return TweakState.Unknown;
        return mode == _desiredStartMode ? TweakState.Applied : TweakState.NotApplied;
    }

    public void Apply()
    {
        if (!ServiceHelper.ServiceExists(_serviceName)) return;
        var origMode = ServiceHelper.GetStartMode(_serviceName) ?? _defaultRevertStartMode;
        var running = ServiceHelper.IsRunning(_serviceName);
        BackupStore.EnsureServiceBackup(_serviceName, origMode, running, Id);
        ServiceHelper.SetStartMode(_serviceName, _desiredStartMode, stopIfDisabled: _desiredStartMode == 4);
        AppLogger.Info($"Hizmet ayarı uygulandı: {_serviceName} -> {_desiredStartMode}");
    }

    public void Revert()
    {
        if (!ServiceHelper.ServiceExists(_serviceName)) return;
        var backup = BackupStore.PopServiceBackup(_serviceName);
        var targetMode = backup?.OriginalStartMode ?? _defaultRevertStartMode;
        ServiceHelper.SetStartMode(_serviceName, targetMode, stopIfDisabled: false);
        if (backup?.WasRunning == true || (backup == null && targetMode == 2))
        {
            ServiceHelper.StartService(_serviceName);
        }
        AppLogger.Info($"Hizmet geri alındı: {_serviceName} -> {targetMode}");
    }
}

public sealed class CommandTweak : ITweak
{
    private readonly Func<SystemProfile, bool>? _applicable;
    private readonly Func<TweakState> _getState;
    private readonly Action _apply;
    private readonly Action _revert;

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public TweakCategory Category { get; }
    public TweakRisk Risk { get; }
    public bool RequiresReboot { get; }
    public string? WarningNote { get; }

    public CommandTweak(
        string id,
        string title,
        string description,
        TweakCategory category,
        TweakRisk risk,
        bool requiresReboot,
        Func<TweakState> getState,
        Action apply,
        Action revert,
        Func<SystemProfile, bool>? applicable = null,
        string? warningNote = null)
    {
        Id = id;
        Title = title;
        Description = description;
        Category = category;
        Risk = risk;
        RequiresReboot = requiresReboot;
        _getState = getState;
        _apply = apply;
        _revert = revert;
        _applicable = applicable;
        WarningNote = warningNote;
    }

    public bool Applicable(SystemProfile profile) => _applicable?.Invoke(profile) ?? true;
    public TweakState GetState()
    {
        try { return _getState(); }
        catch { return TweakState.Unknown; }
    }

    public void Apply()
    {
        _apply();
        if (RequiresReboot)
            SettingsStore.Update(s => s.PendingReboot = true);
        AppLogger.Info($"Ayar uygulandı: {Title} ({Id})");
    }

    public void Revert()
    {
        _revert();
        AppLogger.Info($"Ayar geri alındı: {Title} ({Id})");
    }
}
