using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record RuntimeStatusSummary(
    bool HasVcRedistX64,
    bool HasVcRedistX86,
    bool HasDirectX9,
    bool WingetAvailable,
    string VcX64Version,
    string VcX86Version);

public sealed record WingetUpdateItem(
    string Name,
    string Id,
    string CurrentVersion,
    string AvailableVersion);

public static class RuntimeCheckService
{
    public static RuntimeStatusSummary CheckInstalledRuntimes()
    {
        var (x64Found, x64Ver) = FindVcRedist(RegistryView.Registry64, "x64");
        var (x86Found, x86Ver) = FindVcRedist(RegistryView.Registry32, "x86");
        if (!x86Found)
            (x86Found, x86Ver) = FindVcRedist(RegistryView.Registry64, "x86");

        var dxPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "d3dx9_43.dll");
        var hasDx = File.Exists(dxPath);

        bool wingetOk = false;
        try
        {
            var r = ProcessRunner.RunSync("winget", "--version", 5000, useUtf8: true);
            wingetOk = r.ExitCode == 0;
        }
        catch { }

        return new RuntimeStatusSummary(x64Found, x86Found, hasDx, wingetOk, x64Ver, x86Ver);
    }

    private static (bool Found, string Version) FindVcRedist(RegistryView view, string archToken)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false);
            if (key == null) return (false, "");

            foreach (var sub in key.GetSubKeyNames())
            {
                using var item = key.OpenSubKey(sub, false);
                var name = item?.GetValue("DisplayName")?.ToString() ?? "";
                if (name.Contains("Visual C++", StringComparison.OrdinalIgnoreCase)
                    && (name.Contains("2015", StringComparison.OrdinalIgnoreCase) || name.Contains("2022", StringComparison.OrdinalIgnoreCase))
                    && name.Contains(archToken, StringComparison.OrdinalIgnoreCase))
                {
                    var ver = item?.GetValue("DisplayVersion")?.ToString() ?? "Yüklü";
                    return (true, ver);
                }
            }
        }
        catch { }
        return (false, "");
    }

    public static async Task<List<WingetUpdateItem>> CheckWingetUpgradesAsync(CancellationToken ct = default)
    {
        var list = new List<WingetUpdateItem>();
        var res = await ProcessRunner.RunAsync(
            "winget",
            "upgrade --accept-source-agreements --disable-interactivity",
            null,
            ct,
            timeoutMs: 60000,
            useUtf8: true).ConfigureAwait(false);

        var lines = res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        bool afterSeparator = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (!afterSeparator)
            {
                if (line.StartsWith("---", StringComparison.Ordinal))
                    afterSeparator = true;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line) || line.Contains("upgrades available", StringComparison.OrdinalIgnoreCase) || line.Contains("yükseltme", StringComparison.OrdinalIgnoreCase))
                continue;

            // Split by 2+ spaces (standard winget column formatting)
            var cols = Regex.Split(line.Trim(), @"\s{2,}");
            if (cols.Length >= 4)
            {
                list.Add(new WingetUpdateItem(cols[0], cols[1], cols[2], cols[3]));
            }
        }

        return list;
    }

    public static Task<ProcessResult> UpgradePackageAsync(string id, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        return ProcessRunner.RunAsync(
            "winget",
            $"upgrade --id \"{id}\" -e --accept-package-agreements --accept-source-agreements --disable-interactivity",
            progress,
            ct,
            timeoutMs: 300000,
            useUtf8: true);
    }

    public static async Task<bool> InstallVcRedistAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("Visual C++ 2015-2022 x64 kuruluyor/güncelleniyor...");
        var r64 = await ProcessRunner.RunAsync(
            "winget",
            "install --id Microsoft.VCRedist.2015+.x64 -e --accept-package-agreements --accept-source-agreements --disable-interactivity",
            progress,
            ct,
            timeoutMs: 300000,
            useUtf8: true).ConfigureAwait(false);

        progress?.Report("Visual C++ 2015-2022 x86 kuruluyor/güncelleniyor...");
        var r86 = await ProcessRunner.RunAsync(
            "winget",
            "install --id Microsoft.VCRedist.2015+.x86 -e --accept-package-agreements --accept-source-agreements --disable-interactivity",
            progress,
            ct,
            timeoutMs: 300000,
            useUtf8: true).ConfigureAwait(false);

        return r64.ExitCode == 0 || r86.ExitCode == 0;
    }
}
