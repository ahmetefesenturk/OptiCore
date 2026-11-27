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
    private const string TcpipQosRegPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\QoS";
    private const string QosPoliciesRegPath = @"SOFTWARE\Policies\Microsoft\Windows\QoS";

    internal static readonly string[] BackgroundThrottleExes =
    {
        "Medal.exe",
        "MedalEncoder.exe",
        "Overwolf.exe",
        "OverwolfBrowser.exe",
        "OverwolfHelper.exe",
        "OverwolfHelper64.exe",
        "Outplayed.exe",
        "OneDrive.exe",
        "steam.exe",
        "EpicGamesLauncher.exe"
    };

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
            BuildTcpBbr2Tweak(),
            BuildTcpBufferbloatRxTweak(),
            BuildAdapterPowerManagementTweak(),
            BuildRscOffTweak(),
            BuildInterruptModerationTweak(),
            BuildEthernetEeeOffTweak(),
            BuildEthernetFlowControlOffTweak(),
            BuildQosGamingTweak(),
            BuildBackgroundUploadThrottleQosTweak(),
            BuildWifiPowerMaxTweak(),
            BuildWifiDriverAntiSpikeTweak(),
            BuildWifiPreferred5GhzTweak(),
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
            "Nagle Algoritmasını Kapat (Kablolu Ethernet)",
            "Kablolu bağlantıda küçük oyun paketlerinin biriktirilmeden anında gönderilmesini sağlar.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            applicable: p => p.ActiveAdapter?.IsEthernet == true,
            warningNote: "Yalnızca kablolu Ethernet içindir; Wi-Fi bağlantıda TcpAckFrequency=1 ters etki yapıp ping dalgalanmasını artırabilir.",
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
            "Windows 11 Modern TCP Yığını (CUBIC / RSS / 1000ms RTO)",
            "Windows 11 düşük gecikmeli modern TCP ayarlarını (Normal AutoTuning, RSS, RFC1323 Timestamps, 1000ms RTO ve CUBIC) uygular.",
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
                        new ObjectQuery("SELECT AutoTuningLevelLocal, CongestionProvider FROM MSFT_NetTCPSetting WHERE SettingName='Internet'"));
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var auto = obj["AutoTuningLevelLocal"]?.ToString() ?? "";
                        var cc = obj["CongestionProvider"]?.ToString() ?? "";
                        bool autoOk = auto == "3" || auto == "2" || auto.Equals("Normal", StringComparison.OrdinalIgnoreCase) || auto.Equals("Restricted", StringComparison.OrdinalIgnoreCase);
                        bool ccOk = cc == "4" || cc == "5" || cc.Contains("CUBIC", StringComparison.OrdinalIgnoreCase) || cc.Contains("BBR2", StringComparison.OrdinalIgnoreCase);
                        return (autoOk && ccOk) ? TweakState.Applied : TweakState.NotApplied;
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
                BackupStore.EnsureCustomBackup("net-tcp-global", "applied", "net-tcp-global", "TCP Modern Ayarları");
                if (!BackupStore.HasBackupForTweak("net-tcp-bufferbloat-rx"))
                    TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global rss=enabled");
                TryNetsh("int tcp set global ecncapability=disabled");
                TryNetsh("int tcp set global nonsackrttresiliency=disabled");
                TryNetsh("int tcp set global timestamps=allowed");
                TryNetsh("int tcp set global initialRto=1000");
                if (!BackupStore.HasBackupForTweak("net-tcp-bbr2"))
                    TryNetsh("int tcp set supplemental internet congestionprovider=cubic");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-tcp-global");
                TryNetsh("int tcp set global autotuninglevel=normal");
                TryNetsh("int tcp set global ecncapability=disabled");
                TryNetsh("int tcp set global timestamps=allowed");
                TryNetsh("int tcp set global initialRto=1000");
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

    private static CommandTweak BuildTcpBbr2Tweak()
    {
        return new CommandTweak(
            "net-tcp-bbr2",
            "Windows 11 BBR2 Tıkanıklık Kontrolü (Upload Bufferbloat Kırıcı)",
            "Kayıp tabanlı CUBIC yerine gecikme odaklı modern BBR2 algoritmasını, 100ms MinRTO ve RACK/TLP'yi etkinleştirerek yük altındaki ping sıçramasını (özellikle Upload Bufferbloat) düşürür.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: _ => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621),
            warningNote: "Yalnızca Internet şablonuna uygulanır (yerel loopback trafiğine dokunmaz). Eski bir VPN veya uygulamada sorun hissederseniz tek tıkla CUBIC'e döner.",
            getState: () =>
            {
                try
                {
                    var res = ProcessRunner.RunSync("netsh", "int tcp show supplemental", 5000);
                    if (res.ExitCode != 0) return TweakState.Unknown;
                    return Regex.IsMatch(res.StdOut, @"Congestion Control Provider\s*:\s*bbr2", RegexOptions.IgnoreCase)
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch
                {
                    return TweakState.Unknown;
                }
            },
            apply: () =>
            {
                BackupStore.EnsureCustomBackup("net-tcp-bbr2", "cubic", "net-tcp-bbr2", "TCP CongestionProvider");
                var r = ProcessRunner.RunSync("netsh", "int tcp set supplemental internet congestionprovider=bbr2", 8000);
                if (r.ExitCode != 0)
                {
                    BackupStore.PopCustomBackup("net-tcp-bbr2");
                    throw new InvalidOperationException("Bu Windows sürümü BBR2 tıkanıklık kontrolünü desteklemiyor.");
                }
                ProcessRunner.RunSync("netsh", "int tcp set supplemental internet minrto=100 rack=enabled taillossprobe=enabled", 8000);
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-tcp-bbr2") ?? "cubic";
                ProcessRunner.RunSync("netsh", $"int tcp set supplemental internet congestionprovider={orig}", 8000);
                ProcessRunner.RunSync("netsh", "int tcp set supplemental internet minrto=300", 8000);
            });
    }

    private static CommandTweak BuildTcpBufferbloatRxTweak()
    {
        return new CommandTweak(
            "net-tcp-bufferbloat-rx",
            "TCP Alım Penceresini Sınırla (Download Bufferbloat Azaltıcı)",
            "Windows TCP alım penceresini 'restricted' moduna alarak indirme sırasında modem/ISS tamponunun taşmasını (Download Active ms) PC tarafından sınırlar.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            warningNote: "İndirme sırasındaki ping artışını (Download Bufferbloat) azaltmaya yardımcı olur; çok uzak sunucularda tekil indirme hızı %5–10 sınırlanabilir. Tam A/A+ için modemde IntelliQoS / SQM önerilir.",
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
                        var auto = obj["AutoTuningLevelLocal"]?.ToString() ?? "";
                        return (auto == "2" || auto.Equals("Restricted", StringComparison.OrdinalIgnoreCase))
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
                BackupStore.EnsureCustomBackup("net-tcp-bufferbloat-rx", "normal", "net-tcp-bufferbloat-rx", "TCP AutoTuningLevel");
                var r = ProcessRunner.RunSync("netsh", "int tcp set global autotuninglevel=restricted", 8000);
                if (r.ExitCode != 0)
                    throw new InvalidOperationException($"TCP AutoTuning ayarlanamadı: {r.StdOut.Trim()} {r.StdErr.Trim()}");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-tcp-bufferbloat-rx") ?? "normal";
                ProcessRunner.RunSync("netsh", $"int tcp set global autotuninglevel={orig}", 8000);
            });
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
                    using var key = hklm.OpenSubKey(QosPoliciesRegPath, false);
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

                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA", "net-qos-gaming", "TCP/IP QoS NLA Bypass");
                RegistryHelper.WriteValue(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA", RegistryValueKind.String, "1");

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
                if (!BackupStore.HasBackupForTweak("net-qos-bg-throttle"))
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA");
            });
    }

    private static CommandTweak BuildBackgroundUploadThrottleQosTweak()
    {
        return new CommandTweak(
            "net-qos-bg-throttle",
            "Klip / Overlay Arka Plan Hız Sınırı (Medal, Overwolf, Steam → 5 Mbps + DSCP 8)",
            "Medal, Overwolf, OneDrive ve oyun başlatıcılarını kapatmadan arka plan çıkış hızlarını 5 Mbps ve en düşük Wi-Fi WMM kuyruğuyla (DSCP 8) sınırlar; oyun içi 500 ms ping ve geri atma (rubberbanding) sıçramalarını önler.",
            TweakCategory.Network,
            TweakRisk.Guvenli,
            false,
            getState: () =>
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var key = hklm.OpenSubKey(QosPoliciesRegPath, false);
                    if (key == null) return TweakState.NotApplied;
                    return key.GetSubKeyNames().Any(n => n.StartsWith("OptiCore_BgThrottle_", StringComparison.OrdinalIgnoreCase))
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                catch { return TweakState.Unknown; }
            },
            apply: () =>
            {
                BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA", "net-qos-bg-throttle", "TCP/IP QoS NLA Bypass");
                RegistryHelper.WriteValue(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA", RegistryValueKind.String, "1");

                var commands = BackgroundThrottleExes.Select(exe =>
                {
                    var pol = $"OptiCore_BgThrottle_{Path.GetFileNameWithoutExtension(exe)}".Replace("'", "''");
                    var escapedExe = exe.Replace("'", "''");
                    return $"Remove-NetQosPolicy -Name '{pol}' -Confirm:$false -ErrorAction SilentlyContinue; " +
                           $"New-NetQosPolicy -Name '{pol}' -AppPathNameMatchCondition '{escapedExe}' -DSCPAction 8 -ThrottleRateActionBitsPerSecond 5000000 -NetworkProfile All -ErrorAction Stop | Out-Null";
                });
                var script = string.Join("; ", commands);
                var res = ProcessRunner.RunPowerShellSync(script, 15000);
                if (res.ExitCode != 0)
                    throw new InvalidOperationException($"Arka plan QoS kuralı uygulanamadı: {res.StdErr.Trim()}");

                BackupStore.EnsureCustomBackup("net-qos-bg-throttle", "applied", "net-qos-bg-throttle", "Arka Plan Klip/Overlay QoS Sınırı");
            },
            revert: () =>
            {
                BackupStore.PopCustomBackup("net-qos-bg-throttle");
                ProcessRunner.RunPowerShellSync(
                    "Get-NetQosPolicy -ErrorAction SilentlyContinue | Where-Object {$_.Name -like 'OptiCore_BgThrottle_*'} | Remove-NetQosPolicy -Confirm:$false -ErrorAction SilentlyContinue",
                    12000);
                if (!BackupStore.HasBackupForTweak("net-qos-gaming"))
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, TcpipQosRegPath, "Do not use NLA");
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

    private static CommandTweak BuildRscOffTweak()
    {
        return new CommandTweak(
            "net-rsc-off",
            "Ağ Paketi Birleştirmeyi (RSC) Kapat (Eski Kartlar / İsteğe Bağlı)",
            "Ağ kartının indirme paketlerini birleştiren Receive Segment Coalescing (RSC) özelliğini kapatır.",
            TweakCategory.Network,
            TweakRisk.Gelismis,
            false,
            applicable: p => p.ActiveAdapter != null,
            warningNote: "Wi-Fi 6 (802.11ax) kartlarda RSC'yi kapatmak indirme hızını düşürebilir ve Download Bufferbloat'ı artırabilir. Yalnızca eski ağ kartlarında anlık ping sıçraması yaşıyorsanız deneyin; tek tıkla geri alınır.",
            getState: () =>
            {
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (string.IsNullOrWhiteSpace(adapterName)) return TweakState.Unknown;
                var escaped = adapterName.Replace("'", "''");
                var res = ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapterRsc -Name '{escaped}' -ErrorAction SilentlyContinue | Select-Object -First 1 | ForEach-Object {{ \"$($_.IPv4Enabled),$($_.IPv6Enabled)\" }}",
                    6000);
                var raw = res.StdOut.Trim();
                if (string.IsNullOrWhiteSpace(raw) || !raw.Contains(',')) return TweakState.Unknown;
                var parts = raw.Split(',');
                bool v4 = parts[0].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                bool v6 = parts[1].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                return (!v4 && !v6) ? TweakState.Applied : TweakState.NotApplied;
            },
            apply: () =>
            {
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name
                    ?? throw new InvalidOperationException("Etkin ağ bağdaştırıcısı bulunamadı.");
                var escaped = adapterName.Replace("'", "''");
                var cur = ProcessRunner.RunPowerShellSync(
                    $"Get-NetAdapterRsc -Name '{escaped}' -ErrorAction SilentlyContinue | Select-Object -First 1 | ForEach-Object {{ \"$($_.IPv4Enabled),$($_.IPv6Enabled)\" }}",
                    6000).StdOut.Trim();
                BackupStore.EnsureCustomBackup("net-rsc-off", string.IsNullOrWhiteSpace(cur) ? "True,True" : cur, "net-rsc-off", $"RSC ({adapterName})");
                var res = ProcessRunner.RunPowerShellSync($"Disable-NetAdapterRsc -Name '{escaped}' -IPv4 -IPv6 -ErrorAction Stop", 10000);
                if (res.ExitCode != 0)
                    throw new InvalidOperationException($"RSC kapatılamadı: {res.StdErr.Trim()}");
            },
            revert: () =>
            {
                var orig = BackupStore.PopCustomBackup("net-rsc-off") ?? "True,True";
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                if (string.IsNullOrWhiteSpace(adapterName)) return;
                var escaped = adapterName.Replace("'", "''");
                var parts = orig.Split(',');
                bool v4 = parts.Length < 1 || parts[0].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                bool v6 = parts.Length < 2 || parts[1].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
                var flags = $"{(v4 ? "-IPv4" : "")} {(v6 ? "-IPv6" : "")}".Trim();
                if (string.IsNullOrWhiteSpace(flags)) flags = "-IPv4 -IPv6";
                ProcessRunner.RunPowerShellSync($"Enable-NetAdapterRsc -Name '{escaped}' {flags} -ErrorAction SilentlyContinue", 10000);
            });
    }

    private static CommandTweak BuildWifiDriverAntiSpikeTweak()
    {
        (string Keyword, string[] PreferredLabels, string FallbackValue)[] driverSpecs =
        {
            ("RoamIndicateTh", new[] { "Lowest", "Minimum", "Min", "Disabled" }, "1"),
            ("RoamAggressiveness", new[] { "Lowest", "Minimum", "Min", "Disabled" }, "1"),
            ("RoamingAggressiveness", new[] { "Lowest", "Minimum", "Min", "Disabled" }, "1"),
            ("RoamSensitivityLevel", new[] { "Lowest", "Minimum", "Min", "Disabled" }, "1"),
            ("LowPowerEnable", new[] { "Disabled", "Off", "No SMPS" }, "0"),
            ("PowerSaveMode", new[] { "Disabled", "Off", "CAM", "No SMPS" }, "0"),
            ("MIMOPowerSaveMode", new[] { "No SMPS", "Disabled", "Off" }, "0"),
            ("UAPSDSupport", new[] { "Disabled", "Off" }, "0"),
            ("uAPSD", new[] { "Disabled", "Off" }, "0"),
            ("TxPowerLevel", new[] { "Highest", "100%", "Maximum" }, "0"),
            ("TransmitPower", new[] { "Highest", "100%", "Maximum" }, "5")
        };

        string ResolveTarget(string nicKey, (string Keyword, string[] PreferredLabels, string FallbackValue) spec)
        {
            var enumMap = NicDriverEnumHelper.ReadParamEnum(nicKey, spec.Keyword);
            return NicDriverEnumHelper.ResolveEnumValue(enumMap, spec.PreferredLabels) ?? spec.FallbackValue;
        }

        return new CommandTweak(
            "net-wifi-roam-power",
            "Wi-Fi Sürücü Roaming & Güç Tasarrufunu Optimize Et",
            "Wi-Fi kartının (MediaTek/Intel/Realtek) sürücü parametre tablosunu okuyarak güç tasarrufunu kapatır, verici gücünü en üste ve dolaşım hassasiyetini en düşüğe ayarlar.",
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
                foreach (var spec in driverSpecs)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, spec.Keyword)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(cur)) continue;
                    foundAny = true;
                    var target = ResolveTarget(nicKey, spec);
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

                foreach (var spec in driverSpecs)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, spec.Keyword)?.ToString()?.Trim();
                    if (cur == null) continue;
                    var target = ResolveTarget(nicKey, spec);

                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, spec.Keyword, "net-wifi-roam-power", $"Wi-Fi {spec.Keyword}");
                    if (string.Equals(cur, target, StringComparison.OrdinalIgnoreCase))
                        continue;

                    RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, spec.Keyword, RegistryValueKind.String, target);
                    if (!string.IsNullOrEmpty(escapedAdapter))
                    {
                        ProcessRunner.RunPowerShellSync(
                            $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{spec.Keyword}' -RegistryValue '{target}' -NoRestart -ErrorAction SilentlyContinue");
                    }
                }
                if (!string.IsNullOrEmpty(escapedAdapter))
                {
                    ProcessRunner.RunPowerShellSync($"Restart-NetAdapter -Name '{escapedAdapter}' -Confirm:$false -ErrorAction SilentlyContinue", 12000);
                }
            },
            revert: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return;

                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                foreach (var spec in driverSpecs)
                {
                    BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, spec.Keyword);
                    var restored = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, spec.Keyword)?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(restored) && !string.IsNullOrEmpty(escapedAdapter))
                    {
                        ProcessRunner.RunPowerShellSync(
                            $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{spec.Keyword}' -RegistryValue '{restored}' -NoRestart -ErrorAction SilentlyContinue");
                    }
                }
                if (!string.IsNullOrEmpty(escapedAdapter))
                {
                    ProcessRunner.RunPowerShellSync($"Restart-NetAdapter -Name '{escapedAdapter}' -Confirm:$false -ErrorAction SilentlyContinue", 12000);
                }
            });
    }

    private static CommandTweak BuildWifiPreferred5GhzTweak()
    {
        string[] keywords = { "PreferredBand", "RoamingPreferredBandType" };
        string[] prefLabels = { "Prefer 5GHz", "5GHz", "5 GHz" };

        return new CommandTweak(
            "net-wifi-pref-5ghz",
            "Wi-Fi 5 GHz Bandını Önceliklendir (Preferred Band)",
            "Çift bantlı modemlerde Wi-Fi kartının oyun ortasında kalabalık 2.4 GHz bandına düşmesini önler.",
            TweakCategory.Network,
            TweakRisk.Orta,
            false,
            applicable: p => p.ActiveAdapter?.IsWifi == true,
            warningNote: "Modemin 5 GHz kapsama alanı dışındaysanız tekrar eski haline alabilirsiniz.",
            getState: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return TweakState.Unknown;
                foreach (var kw in keywords)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (string.IsNullOrEmpty(cur)) continue;
                    var enumMap = NicDriverEnumHelper.ReadParamEnum(nicKey, kw);
                    var target = NicDriverEnumHelper.ResolveEnumValue(enumMap, prefLabels) ?? "2";
                    return string.Equals(cur, target, StringComparison.OrdinalIgnoreCase)
                        ? TweakState.Applied
                        : TweakState.NotApplied;
                }
                return TweakState.Unknown;
            },
            apply: () =>
            {
                var nicKey = FindActiveNicClassSubKey()
                    ?? throw new InvalidOperationException("Wi-Fi bağdaştırıcısı bulunamadı.");
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";

                foreach (var kw in keywords)
                {
                    var cur = RegistryHelper.ReadValue(RegistryHive.LocalMachine, nicKey, kw)?.ToString()?.Trim();
                    if (cur == null) continue;
                    var enumMap = NicDriverEnumHelper.ReadParamEnum(nicKey, kw);
                    var target = NicDriverEnumHelper.ResolveEnumValue(enumMap, prefLabels) ?? "2";

                    BackupStore.EnsureRegistryBackup(RegistryHive.LocalMachine, nicKey, kw, "net-wifi-pref-5ghz", $"Wi-Fi {kw}");
                    if (!string.Equals(cur, target, StringComparison.OrdinalIgnoreCase))
                    {
                        RegistryHelper.WriteValue(RegistryHive.LocalMachine, nicKey, kw, RegistryValueKind.String, target);
                        if (!string.IsNullOrEmpty(escapedAdapter))
                        {
                            ProcessRunner.RunPowerShellSync(
                                $"Set-NetAdapterAdvancedProperty -Name '{escapedAdapter}' -RegistryKeyword '{kw}' -RegistryValue '{target}' -ErrorAction SilentlyContinue");
                        }
                    }
                    break;
                }
            },
            revert: () =>
            {
                var nicKey = FindActiveNicClassSubKey();
                if (nicKey == null) return;
                var adapterName = Services.SystemProfiler.ReadActiveAdapter()?.Name;
                var escapedAdapter = adapterName?.Replace("'", "''") ?? "";
                foreach (var kw in keywords)
                {
                    if (!BackupStore.RestoreRegistryBackup(RegistryHive.LocalMachine, nicKey, kw)) continue;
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

internal static class NicDriverEnumHelper
{
    internal static Dictionary<string, string> ReadParamEnum(string nicClassSubKey, string keyword)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var enumKey = hklm.OpenSubKey($@"{nicClassSubKey}\Ndi\params\{keyword}\enum", writable: false);
            if (enumKey == null) return map;
            foreach (var name in enumKey.GetValueNames())
            {
                var val = enumKey.GetValue(name)?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(val))
                    map[name.Trim()] = val;
            }
        }
        catch { }
        return map;
    }

    internal static string? ResolveEnumValue(IReadOnlyDictionary<string, string> enumMap, params string[] preferredLabels)
    {
        if (enumMap.Count == 0 || preferredLabels.Length == 0)
            return null;

        foreach (var preferred in preferredLabels)
        {
            foreach (var kv in enumMap)
            {
                if (kv.Value.Contains(preferred, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
            }
        }
        return null;
    }
}
