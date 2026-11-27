using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.Core.Tweaks;

internal static class NetworkTweaks
{
    internal static IEnumerable<ITweak> Build()
    {
        return new ITweak[]
        {
            new RegistryTweak(
                "net-throttling",
                "Ağ Kısıtlamasını Kaldır (NetworkThrottlingIndex)",
                "Multimedya oynatılırken Windows'un ağ paketlerini saniyede 10'la kısıtlamasını kaldırır.",
                TweakCategory.Network,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", RegistryValueKind.DWord, unchecked((int)0xFFFFFFFF))
                }),

            BuildNagleTweak(),

            new RegistryTweak(
                "net-psched",
                "QoS Bant Genişliği Rezervasyonunu Sıfırla",
                "Windows'un sistem güncellemeleri için ayırabileceği varsayılan QoS sınırını sıfırlar.",
                TweakCategory.Network,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Psched", "NonBestEffortLimit", RegistryValueKind.DWord, 0)
                }),

            BuildNetshTcpTweak(),
            BuildAdapterPowerManagementTweak(),
            BuildInterruptModerationTweak(),
            BuildEthernetEeeOffTweak(),
            BuildEthernetFlowControlOffTweak(),
            BuildQosGamingTweak(),
            BuildWifiPowerMaxTweak(),
            BuildWifiDriverAntiSpikeTweak(),
            BuildWifiBgScanOffTweak(),

            new RegistryTweak(
                "net-dns-neg-cache",
                "Hatalı DNS Önbellek Beklemesini Sıfırla",
                "Anlık ağ kopmalarında başarısız DNS kayıtlarının önbellekte takılı kalmasını önler.",
                TweakCategory.Network,
                TweakRisk.Guvenli,
                false,
                new[]
                {
                    new RegistryEntrySpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters", "MaxNegativeCacheTtl", RegistryValueKind.DWord, 0)
                })
        };
    }

    private static string? FindActiveNicClassSubKey()
    {
        try
        {
            var guid = Services.SystemProfiler.ReadActiveAdapter()?.InterfaceGuid;
            if (string.IsNullOrEmpty(guid)) return null;
            const string classRoot = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var root = hklm.OpenSubKey(classRoot, false);
            if (root == null) return null;
            foreach (var sub in root.GetSubKeyNames())
            {
                if (!sub.StartsWith("0", StringComparison.Ordinal)) continue;
                using var k = root.OpenSubKey(sub, false);
                var netCfgId = k?.GetValue("NetCfgInstanceId")?.ToString();
                if (string.Equals(netCfgId, guid, StringComparison.OrdinalIgnoreCase))
                    return $@"{classRoot}\{sub}";
            }
        }
        catch { }
        return null;
    }

    private static CommandTweak BuildNagleTweak()
    {
        const string interfacesRoot = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

        static List<string> GetActiveInterfaceSubKeys()
        {
            var keys = new List<string>();
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var root = hklm.OpenSubKey(interfacesRoot, false);
                if (root == null) return keys;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub, false);
                    if (k == null) continue;
                    var dhcpIp = k.GetValue("DhcpIPAddress")?.ToString() ?? "";
                    var staticIp = k.GetValue("IPAddress") is string[] arr ? string.Join("", arr) : k.GetValue("IPAddress")?.ToString() ?? "";
                    if ((!string.IsNullOrWhiteSpace(dhcpIp) && dhcpIp != "0.0.0.0")
                        || (!string.IsNullOrWhiteSpace(staticIp) && staticIp != "0.0.0.0"))
                    {
                        keys.Add($@"{interfacesRoot}\{sub}");
                    }
                }
            }
            catch { }
            return keys;
        }

        return new CommandTweak(
            "net-nagle",
            "Nagle Algoritmasını Kapat (TcpAckFrequency / TCPNoDelay)",
            "Küçük oyun paketlerinin biriktirilmeden anında gönderilmesini sağlayarak gecikmeyi düşürür.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                var keys = GetActiveInterfaceSubKeys();
                if (keys.Count == 0) return TweakState.Unknown;
                foreach (var k in keys)
                {
                    var ack = RegistryHelper.ReadValue(RegistryHive.LocalMachine, k, "TcpAckFrequency");
                    var nd = RegistryHelper.ReadValue(RegistryHive.LocalMachine, k, "TCPNoDelay");
                    if (!RegistryHelper.ValuesMatch(ack, 1, RegistryValueKind.DWord)
                        || !RegistryHelper.ValuesMatch(nd, 1, RegistryValueKind.DWord))
                        return TweakState.NotApplied;
                }
                return TweakState.Applied;
            },
            apply: () =>
            {
                var keys = GetActiveInterfaceSubKeys();
                foreach (var k in keys)
                {
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, k, "TcpAckFrequency", "net-nagle", "Nagle TcpAckFrequency");
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, k, "TCPNoDelay", "net-nagle", "Nagle TCPNoDelay");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, k, "TcpAckFrequency", RegistryValueKind.DWord, 1);
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, k, "TCPNoDelay", RegistryValueKind.DWord, 1);
                }
            },
            revert: () =>
            {
                foreach (var k in GetActiveInterfaceSubKeys())
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, k, "TcpAckFrequency");
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, k, "TCPNoDelay");
                }
            });
    }

    private static CommandTweak BuildNetshTcpTweak()
    {
        return new CommandTweak(
            "net-tcp-global",
            "TCP Genel Ayarlarını Optimize Et (AutoTuning / RSS / CTCP)",
            "TCP pencere ölçekleme (normal), RSS ve düşük gecikmeli tıkanıklık denetimini ayarlar.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                try
                {
                    var scope = new ManagementScope(@"\\.\root\StandardCimv2");
                    scope.Connect();
                    using var searcher = new ManagementObjectSearcher(scope,
                        new ObjectQuery("SELECT AutoTuningLevelLocal FROM MSFT_NetTCPSetting WHERE SettingName='Internet'"));
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var v = obj["AutoTuningLevelLocal"]?.ToString() ?? "";
                        return (v == "3" || v.Equals("Normal", StringComparison.OrdinalIgnoreCase))
                            ? TweakState.Applied
                            : TweakState.NotApplied;
                    }
                    return TweakState.Unknown;
                }
                catch
                {
                    return TweakState.Unknown;
                }
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("net-tcp-global", "applied", "net-tcp-global", "TCP Genel Ayarları");
                TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global rss=enabled");
                TryNetsh("int tcp set global timestamps=disabled");
                TryNetsh("int tcp set global initialRto=2000");
                TryNetsh("int tcp set supplemental internet congestionprovider=ctcp");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-tcp-global");
                TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global initialRto=3000");
                TryNetsh("int tcp set supplemental internet congestionprovider=default");
            });

        static void TryNetsh(string args)
        {
            try
            {
                var r = ProcessRunner.RunSync("netsh", args, 8000);
                if (r.ExitCode != 0)
                    AppLogger.Warn($"netsh komutu atlandı ({args}): {r.StdOut.Trim()} {r.StdErr.Trim()}");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"netsh hatası ({args}): {ex.Message}");
            }
        }
    }

    private static CommandTweak BuildAdapterPowerManagementTweak()
    {
        return new CommandTweak(
            "net-adapter-power",
            "Ağ Bağdaştırıcısı Güç Tasarrufunu Kapat",
            "Windows'un Ethernet/Wi-Fi kartını uyku moduna alarak ping dalgalanması yaratmasını önler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var val = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "PnPCapabilities");
                if (val == null) return TweakState.NotApplied;
                var flags = Convert.ToInt32(val, CultureInfo.InvariantCulture);
                return (flags & 0x18) != 0 ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey != null)
                {
                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, "PnPCapabilities", "net-adapter-power", "Ağ Kartı PnPCapabilities");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, "PnPCapabilities", RegistryValueKind.DWord, 24);
                }
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (!string.IsNullOrEmpty(adapterName))
                {
                    var escaped = adapterName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Disable-NetAdapterPowerManagement -Name '{escaped}' -NoRestart -ErrorAction SilentlyContinue");
                }
                BackupStore.EnsureCustomBackup("net-adapter-power", "Enabled", "net-adapter-power", "Ağ Kartı Güç Tasarrufu");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-adapter-power");
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey != null)
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, "PnPCapabilities");
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (!string.IsNullOrEmpty(adapterName))
                {
                    var escaped = adapterName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync($"Enable-NetAdapterPowerManagement -Name '{escaped}' -NoRestart -ErrorAction SilentlyContinue");
                }
            });
    }

    private static CommandTweak BuildInterruptModerationTweak()
    {
        return new CommandTweak(
            "net-interrupt-mod",
            "Ethernet Kesme Denetimini (Interrupt Moderation) Kapat",
            "Kablolu bağlantıda paketlerin bekletilmeden işlenmesini sağlar (CPU yükünü hafif artırabilir).",
            TweakCategory.Network,
            TweakRisk.Gelismis,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            warningNote: "Yalnızca kablolu Ethernet kartları için önerilir; CPU kesme sayısını artırır.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "*InterruptModeration")?.ToString()?.Trim();
                if (v == "0") return TweakState.Applied;
                if (v == "1") return TweakState.NotApplied;
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var cur = ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Get-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty RegistryValue",
                    8000).StdOut.Trim();
                BackupStore.EnsureCustomBackup("net-interrupt-mod", string.IsNullOrEmpty(cur) ? "1" : cur, "net-interrupt-mod", "Interrupt Moderation");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -RegistryValue 0 -ErrorAction SilentlyContinue");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-interrupt-mod") ?? "1";
                ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapter -Physical | Where-Object {{$_.Status -eq 'Up' -and $_.MediaType -match '802.3'}} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*InterruptModeration' -RegistryValue {orig} -ErrorAction SilentlyContinue");
            });
    }

    private static CommandTweak BuildEthernetEeeOffTweak()
    {
        string[] eeeKeywords = { "*EEE", "EEE", "GreenEthernet", "PowerSavingMode" };

        return new CommandTweak(
            "net-eee-off",
            "Ethernet Enerji Tasarrufunu (EEE / Green Ethernet) Kapat",
            "Kablolu ağ kartının düşük trafikte enerji tasarrufu moduna geçip ani ping yükseltmesini önler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                bool foundAny = false;
                foreach (var kw in eeeKeywords)
                {
                    var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    foundAny = true;
                    if (v != "0") return TweakState.NotApplied;
                }
                return foundAny ? TweakState.Applied : TweakState.Unknown;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                if (nicKey != null)
                {
                    foreach (var kw in eeeKeywords)
                    {
                        var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString();
                        if (cur == null) continue;
                        BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, kw, "net-eee-off", $"Ethernet {kw}");
                        RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, kw, RegistryValueKind.String, "0");
                        if (!string.IsNullOrEmpty(escapedAdapter))
                        {
                            ProcessRunner.RunPowerShellSync(
                                $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue");
                        }
                    }
                }
            },
            revert: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                if (nicKey != null)
                {
                    foreach (var kw in eeeKeywords)
                    {
                        BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, kw);
                        var restored = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                        if (!string.IsNullOrEmpty(restored) && !string.IsNullOrEmpty(escapedAdapter))
                        {
                            ProcessRunner.RunPowerShellSync(
                                $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue '{restored}' -NoRestart -ErrorAction SilentlyContinue");
                        }
                    }
                }
            });
    }

    private static CommandTweak BuildEthernetFlowControlOffTweak()
    {
        return new CommandTweak(
            "net-flow-control-off",
            "Ethernet Akış Denetimini (Flow Control) Kapat",
            "Ağ kartının paket bekletme (pause frame) mekanizmasını kapatarak gecikmeyi en aza indirir.",
            TweakCategory.Network,
            TweakRisk.Gelismis,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            warningNote: "Yalnızca kablolu Ethernet kartları için önerilir.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                var v = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, "*FlowControl")?.ToString()?.Trim();
                if (v == "0") return TweakState.Applied;
                if (!string.IsNullOrEmpty(v)) return TweakState.NotApplied;
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var cur = ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Get-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty RegistryValue",
                    8000).StdOut.Trim();
                BackupStore.EnsureCustomBackup("net-flow-control-off", string.IsNullOrEmpty(cur) ? "3" : cur, "net-flow-control-off", "Ethernet Flow Control");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetAdapter -Physical | Where-Object {$_.Status -eq 'Up' -and $_.MediaType -match '802.3'} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -RegistryValue 0 -ErrorAction SilentlyContinue");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-flow-control-off") ?? "3";
                ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapter -Physical | Where-Object {{$_.Status -eq 'Up' -and $_.MediaType -match '802.3'}} | Set-NetAdapterAdvancedProperty -RegistryKeyword '*FlowControl' -RegistryValue {orig} -ErrorAction SilentlyContinue");
            });
    }

    private static CommandTweak BuildQosGamingTweak()
    {
        const string qosRegPath = @"SOFTWARE\Policies\Microsoft\Windows\QoS";
        return new CommandTweak(
            "net-qos-gaming",
            "Oyunlarım İçin QoS Paket Önceliği (DSCP 46)",
            "Oyunlarım listesindeki oyunların ağ paketlerini ağda yüksek öncelikle (DSCP 46) işaretler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            getState: () =>
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = hklm.OpenSubKey(qosRegPath, false);
                    if (key == null) return TweakState.NotApplied;
                    return key.GetSubKeyNames().Any(n => n.StartsWith("OptiCore_QoS_", StringComparison.OrdinalIgnoreCase))
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                var games = SettingsStore.Load().MyGameExes;
                if (games.Count == 0)
                    throw new InvalidOperationException("Önce 'GPU & Oyunlar → Oyunlarım' listesine en az bir oyun .exe dosyası ekleyin.");

                foreach (var game in games)
                {
                    var exeName = Path.GetFileName(game);
                    var policyName = $"OptiCore_QoS_{Path.GetFileNameWithoutExtension(game)}";
                    var escaped = exeName.Replace("'", "''");
                    var escapedPol = policyName.Replace("'", "''");
                    ProcessRunner.RunPowerShellSync(
                        $"Remove-NetQosPolicy -Name '{escapedPol}' -Confirm:$false -ErrorAction SilentlyContinue; " +
                        $"New-NetQosPolicy -Name '{escapedPol}' -AppPathNameMatchCondition '{escaped}' -DSCPAction 46 -NetworkProfile All -ErrorAction Stop | Out-Null");
                }
                BackupStore.EnsureCustomBackup("net-qos-gaming", "applied", "net-qos-gaming", "Oyun QoS DSCP 46");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-qos-gaming");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object {$_.Name -like 'OptiCore_QoS_*'} | Remove-NetQosPolicy -Confirm:$false -ErrorAction SilentlyContinue");
            });
    }

    private static CommandTweak BuildWifiPowerMaxTweak()
    {
        const string subWifi = "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1";
        const string settingPowerMode = "12bbebe6-58d6-4636-95bb-3217ef867c1a";

        return new CommandTweak(
            "net-wifi-power-max",
            "Wi-Fi Güç Tasarrufunu Maksimum Performansa Al (Prizde)",
            "Windows güç planında kablosuz bağdaştırıcının düşük trafikte güç tasarrufuna geçmesini önler (bağlantıyı koparmaz).",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            applicable: p => p.ActiveAdapter?.IsWifi == true,
            getState: () =>
            {
                var res = ProcessRunner.RunSync("powercfg", $"/query scheme_current {subWifi} {settingPowerMode}", 6000);
                if (res.ExitCode != 0) return TweakState.Unknown;
                var matches = Regex.Matches(res.StdOut, @"0x([0-9a-fA-F]{8})");
                if (matches.Count >= 2)
                {
                    var acVal = Convert.ToInt32(matches[^2].Groups[1].Value, 16);
                    return acVal == 0 ? TweakState.Applied : TweakState.NotApplied;
                }
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var res = ProcessRunner.RunSync("powercfg", $"/query scheme_current {subWifi} {settingPowerMode}", 6000);
                string orig = "1";
                var matches = Regex.Matches(res.StdOut, @"0x([0-9a-fA-F]{8})");
                if (matches.Count >= 2)
                    orig = Convert.ToInt32(matches[^2].Groups[1].Value, 16).ToString(CultureInfo.InvariantCulture);

                BackupStore.EnsureCustomBackup("net-wifi-power-max", orig, "net-wifi-power-max", "Wi-Fi Güç Tasarrufu Modu");
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subWifi} {settingPowerMode} 0", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-wifi-power-max") ?? "1";
                ProcessRunner.RunSync("powercfg", $"-setacvalueindex scheme_current {subWifi} {settingPowerMode} {orig}", 8000);
                ProcessRunner.RunSync("powercfg", "-setactive scheme_current", 8000);
            });
    }

    private static CommandTweak BuildWifiDriverAntiSpikeTweak()
    {
        (string Keyword, string TargetValue)[] driverTargets =
        {
            ("RoamIndicateTh", "1"),
            ("RoamAggressiveness", "1"),
            ("RoamingAggressiveness", "1"),
            ("RoamSensitivityLevel", "1"),
            ("LowPowerEnable", "0"),
            ("PowerSaveMode", "0"),
            ("UAPSDSupport", "0")
        };

        return new CommandTweak(
            "net-wifi-roam-power",
            "Wi-Fi Sürücü Roaming & Güç Tasarrufunu Optimize Et",
            "Wi-Fi kartının daha iyi AP aramak için yaptığı ping sıçratan taramaları en aza indirir ve sürücü uyku modunu kapatır.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: p => p.ActiveAdapter?.IsWifi == true,
            warningNote: "Uygulanırken Wi-Fi bağlantısı 2–4 sn yenilenebilir; tek tıkla orijinal sürücü değerlerine geri alınır.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;

                bool foundAny = false;
                foreach (var (kw, target) in driverTargets)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(cur)) continue;
                    foundAny = true;
                    if (!string.Equals(cur, target, StringComparison.OrdinalIgnoreCase))
                        return TweakState.NotApplied;
                }
                return foundAny ? TweakState.Applied : TweakState.Unknown;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey()
                    ?? throw new InvalidOperationException("Etkin Wi-Fi bağdaştırıcısı kayıt defterinde bulunamadı.");
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                foreach (var (kw, target) in driverTargets)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString();
                    if (cur == null) continue;

                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, kw, "net-wifi-roam-power", $"Wi-Fi {kw}");
                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, kw, RegistryValueKind.String, target);
                    if (!string.IsNullOrEmpty(escapedAdapter))
                    {
                        ProcessRunner.RunPowerShellSync(
                            $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue '{target}' -ErrorAction SilentlyContinue");
                    }
                }
            },
            revert: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return;

                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                foreach (var (kw, _) in driverTargets)
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, kw);
                    var restored = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(restored) && !string.IsNullOrEmpty(escapedAdapter))
                    {
                        ProcessRunner.RunPowerShellSync(
                            $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue '{restored}' -ErrorAction SilentlyContinue");
                    }
                }
            });
    }

    private static CommandTweak BuildWifiBgScanOffTweak()
    {
        return new CommandTweak(
            "net-wifi-bgscan-off",
            "Wi-Fi Arka Plan Ağ Taramasını Duraklat (Spike Önleyici)",
            "Windows'un 60 sn'de bir yaptığı ve oyunlarda 100+ ms ping sıçramasına yol açan arka plan Wi-Fi taramasını duraklatır.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: p => p.ActiveAdapter?.IsWifi == true,
            warningNote: "Açıkken Windows yeni Wi-Fi ağlarını taramaz (mevcut bağlantınız sürer); yeni ağa bağlanmak için tek tıkla kapatıp geri açabilirsiniz.",
            getState: () =>
            {
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (string.IsNullOrWhiteSpace(adapterName)) return TweakState.Unknown;
                var res = ProcessRunner.RunSync("netsh", "wlan show autoconfig", 5000);
                if (res.ExitCode != 0) return TweakState.Unknown;
                return Services.WifiOptimizerService.IsAutoConfigEnabled(res.StdOut)
                    ? TweakState.NotApplied
                    : TweakState.Applied;
            },
            apply: () =>
            {
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name
                    ?? throw new InvalidOperationException("Etkin Wi-Fi bağdaştırıcısı bulunamadı.");
                BackupStore.EnsureCustomBackup("net-wifi-bgscan-off", adapterName, "net-wifi-bgscan-off", "Wi-Fi AutoConfig");
                var escaped = adapterName.Replace("\"", "");
                var res = ProcessRunner.RunSync("netsh", $"wlan set autoconfig enabled=no interface=\"{escaped}\"", 6000);
                if (res.ExitCode != 0)
                    throw new InvalidOperationException($"Wi-Fi taraması duraklatılamadı: {res.StdOut.Trim()} {res.StdErr.Trim()}");
            },
            revert: () =>
            {
                var storedName = BackupStore.PopCustomBackup("net-wifi-bgscan-off");
                var adapterName = !string.IsNullOrWhiteSpace(storedName)
                    ? storedName
                    : Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (string.IsNullOrWhiteSpace(adapterName)) return;
                var escaped = adapterName.Replace("\"", "");
                ProcessRunner.RunSync("netsh", $"wlan set autoconfig enabled=yes interface=\"{escaped}\"", 6000);
            });
    }
}
