using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record PingTargetResult(
    string Label,
    string Host,
    double AvgMs,
    long MinMs,
    long MaxMs,
    double JitterMs,
    double LossPercent,
    int Sent,
    int Received)
{
    public string StatusText => Received == 0 ? "Yanıt Yok" : $"{AvgMs:F1} ms";
}

public sealed record DnsBenchmarkResult(
    string ProviderName,
    string PrimaryIp,
    string SecondaryIp,
    double AvgMs,
    bool Reachable,
    bool IsCurrent);

public static class PingTester
{
    public static string? DetectDefaultGateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses)
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                ?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<PingTargetResult> PingHostAsync(
        string label,
        string host,
        int count = 20,
        CancellationToken ct = default)
    {
        var rtts = new List<long>(count);
        using var ping = new Ping();
        var buffer = Encoding.ASCII.GetBytes("opticore-ping-test-32bytes-pad00");

        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, 1500, buffer).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                {
                    rtts.Add(reply.RoundtripTime);
                }
            }
            catch
            {
                // Timeout or unreachable
            }
            if (i < count - 1)
                await Task.Delay(50, ct).ConfigureAwait(false);
        }

        if (rtts.Count == 0)
            return new PingTargetResult(label, host, 0, 0, 0, 0, 100.0, count, 0);

        var avg = rtts.Average();
        var min = rtts.Min();
        var max = rtts.Max();
        double jitter = 0;
        if (rtts.Count > 1)
        {
            double diffSum = 0;
            for (int i = 1; i < rtts.Count; i++)
                diffSum += Math.Abs(rtts[i] - rtts[i - 1]);
            jitter = diffSum / (rtts.Count - 1);
        }
        var loss = (count - rtts.Count) * 100.0 / count;

        return new PingTargetResult(label, host, Math.Round(avg, 1), min, max, Math.Round(jitter, 1), Math.Round(loss, 1), count, rtts.Count);
    }

    public static async Task<List<PingTargetResult>> RunDefaultSuiteAsync(int count = 20, CancellationToken ct = default)
    {
        var targets = new List<(string Label, string Host)>
        {
            ("Cloudflare", "1.1.1.1"),
            ("Google", "8.8.8.8"),
            ("Quad9", "9.9.9.9")
        };

        var gw = DetectDefaultGateway();
        if (!string.IsNullOrEmpty(gw))
            targets.Add(("Varsayılan Ağ Geçidi", gw));

        var settings = SettingsStore.Load();
        foreach (var h in settings.CustomPingHosts.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(h))
                targets.Add(("Özel Sunucu", h.Trim()));
        }

        var tasks = targets.Select(t => PingHostAsync(t.Label, t.Host, count, ct));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.ToList();
    }

    public static async Task<List<PingTargetResult>> RunGameRegionsSuiteAsync(int count = 10, CancellationToken ct = default)
    {
        var regions = new (string Label, string Host)[]
        {
            ("İstanbul / TR (CF Anycast)", "1.1.1.1"),
            ("Frankfurt (EU Central)", "dynamodb.eu-central-1.amazonaws.com"),
            ("Amsterdam / Batı Avrupa", "dynamodb.eu-west-1.amazonaws.com"),
            ("Londra (EU West 2)", "dynamodb.eu-west-2.amazonaws.com"),
            ("Paris (EU West 3)", "dynamodb.eu-west-3.amazonaws.com"),
            ("Stockholm (EU North)", "dynamodb.eu-north-1.amazonaws.com"),
            ("Google Anycast", "8.8.8.8")
        };

        var tasks = regions.Select(r => PingHostAsync(r.Label, r.Host, count, ct));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results
            .OrderBy(r => r.Received == 0 ? 1 : 0)
            .ThenBy(r => r.AvgMs)
            .ToList();
    }

    public static async Task<List<DnsBenchmarkResult>> BenchmarkDnsAsync(CancellationToken ct = default)
    {
        var adapter = SystemProfiler.ReadActiveAdapter();
        var currentPrimary = adapter?.DnsServers.FirstOrDefault() ?? "";

        var providers = new List<(string Name, string Primary, string Secondary)>
        {
            ("Cloudflare", "1.1.1.1", "1.0.0.1"),
            ("Google DNS", "8.8.8.8", "8.8.4.4"),
            ("Quad9", "9.9.9.9", "149.112.112.112"),
            ("AdGuard DNS", "94.140.14.14", "94.140.15.15")
        };

        if (!string.IsNullOrEmpty(currentPrimary) && !providers.Any(p => p.Primary == currentPrimary))
        {
            var sec = adapter?.DnsServers.Length > 1 ? adapter.DnsServers[1] : "";
            providers.Insert(0, ("Mevcut DNS", currentPrimary, sec));
        }

        var results = new List<DnsBenchmarkResult>();
        foreach (var p in providers)
        {
            ct.ThrowIfCancellationRequested();
            var times = new List<double>();
            for (int i = 0; i < 4; i++)
            {
                var ms = await QueryDnsRawUdpAsync(p.Primary, "google.com", ct).ConfigureAwait(false);
                if (ms >= 0) times.Add(ms);
            }

            var isCurrent = string.Equals(p.Primary, currentPrimary, StringComparison.OrdinalIgnoreCase);
            if (times.Count == 0)
                results.Add(new DnsBenchmarkResult(p.Name, p.Primary, p.Secondary, 9999, false, isCurrent));
            else
                results.Add(new DnsBenchmarkResult(p.Name, p.Primary, p.Secondary, Math.Round(times.Average(), 1), true, isCurrent));
        }

        return results.OrderBy(r => r.Reachable ? 0 : 1).ThenBy(r => r.AvgMs).ToList();
    }

    private static readonly Dictionary<string, string> DohTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1.1.1.1"] = "https://cloudflare-dns.com/dns-query",
        ["1.0.0.1"] = "https://cloudflare-dns.com/dns-query",
        ["2606:4700:4700::1111"] = "https://cloudflare-dns.com/dns-query",
        ["2606:4700:4700::1001"] = "https://cloudflare-dns.com/dns-query",
        ["8.8.8.8"] = "https://dns.google/dns-query",
        ["8.8.4.4"] = "https://dns.google/dns-query",
        ["2001:4860:4860::8888"] = "https://dns.google/dns-query",
        ["2001:4860:4860::8844"] = "https://dns.google/dns-query",
        ["9.9.9.9"] = "https://dns.quad9.net/dns-query",
        ["149.112.112.112"] = "https://dns.quad9.net/dns-query",
        ["2620:fe::fe"] = "https://dns.quad9.net/dns-query",
        ["2620:fe::9"] = "https://dns.quad9.net/dns-query",
        ["94.140.14.14"] = "https://dns.adguard-dns.com/dns-query",
        ["94.140.15.15"] = "https://dns.adguard-dns.com/dns-query",
        ["2a10:50c0::ad1:ff"] = "https://dns.adguard-dns.com/dns-query",
        ["2a10:50c0::ad2:ff"] = "https://dns.adguard-dns.com/dns-query"
    };

    private static readonly Dictionary<string, (string Primary, string Secondary)> Ipv6DnsPairs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1.1.1.1"] = ("2606:4700:4700::1111", "2606:4700:4700::1001"),
        ["8.8.8.8"] = ("2001:4860:4860::8888", "2001:4860:4860::8844"),
        ["9.9.9.9"] = ("2620:fe::fe", "2620:fe::9"),
        ["94.140.14.14"] = ("2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff")
    };

    internal static (string Primary, string Secondary)? GetIpv6Pair(string ipv4Primary)
        => !string.IsNullOrWhiteSpace(ipv4Primary) && Ipv6DnsPairs.TryGetValue(ipv4Primary.Trim(), out var pair)
            ? pair
            : null;

    public static void ApplyDnsServers(string primary, string secondary, bool enableDoh = true)
    {
        var adapter = SystemProfiler.ReadActiveAdapter()
            ?? throw new InvalidOperationException("Etkin ağ bağdaştırıcısı bulunamadı.");

        var currentDns = string.Join(",", adapter.DnsServers);
        BackupStore.EnsureCustomBackup($"DNS::{adapter.Name}", currentDns, "dns-custom", $"Önceki DNS ({adapter.Name})");

        var list = string.IsNullOrWhiteSpace(secondary) ? $"'{primary}'" : $"'{primary}','{secondary}'";
        var escapedName = adapter.Name.Replace("'", "''");
        var res = ProcessRunner.RunPowerShellSync($"Set-DnsClientServerAddress -InterfaceAlias '{escapedName}' -ServerAddresses ({list})");
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"DNS ayarlanamadı: {res.StdErr}");

        var configuredDohIps = new List<string>();
        if (enableDoh)
        {
            if (ConfigureDohBestEffort(primary))
                configuredDohIps.Add(primary);
            if (!string.IsNullOrWhiteSpace(secondary) && ConfigureDohBestEffort(secondary))
                configuredDohIps.Add(secondary);
        }

        // Keep IPv6 DNS synchronized with the selected provider so Windows 11 doesn't leak/fall back to ISP/router IPv6 DNS.
        if (Ipv6DnsPairs.TryGetValue(primary, out var v6Pair))
        {
            var curV6 = ProcessRunner.RunPowerShellSync(
                $"(Get-DnsClientServerAddress -InterfaceAlias '{escapedName}' -AddressFamily IPv6 -ErrorAction SilentlyContinue).ServerAddresses -join ','",
                5000).StdOut.Trim();
            BackupStore.EnsureCustomBackup($"DNS6::{adapter.Name}", curV6, "dns-custom", $"Önceki IPv6 DNS ({adapter.Name})");

            ProcessRunner.RunPowerShellSync(
                $"Set-DnsClientServerAddress -InterfaceAlias '{escapedName}' -ServerAddresses ('{v6Pair.Primary}','{v6Pair.Secondary}') -ErrorAction SilentlyContinue",
                6000);

            if (enableDoh)
            {
                if (ConfigureDohBestEffort(v6Pair.Primary))
                    configuredDohIps.Add(v6Pair.Primary);
                if (ConfigureDohBestEffort(v6Pair.Secondary))
                    configuredDohIps.Add(v6Pair.Secondary);
            }
        }

        if (configuredDohIps.Count > 0)
        {
            BackupStore.EnsureCustomBackup(
                $"DOH::{adapter.Name}",
                string.Join(",", configuredDohIps),
                "dns-custom",
                $"DoH Şifreleme ({adapter.Name})");
        }

        ProcessRunner.RunSync("ipconfig", "/flushdns", 10000);
        AppLogger.Info($"DNS değiştirildi ({adapter.Name}): IPv4=({primary}, {secondary}), DoH={enableDoh}");
    }

    private static bool ConfigureDohBestEffort(string ip)
    {
        if (!DohTemplates.TryGetValue(ip, out var template))
            return false;
        try
        {
            var escapedIp = ip.Replace("'", "''");
            var escapedTemplate = template.Replace("'", "''");
            var ps = $"if (Get-DnsClientDohServerAddress -ServerAddress '{escapedIp}' -ErrorAction SilentlyContinue) " +
                     $"{{ Set-DnsClientDohServerAddress -ServerAddress '{escapedIp}' -AutoUpgrade $true -AllowFallbackToUdp $false -ErrorAction Stop }} " +
                     $"else {{ Add-DnsClientDohServerAddress -ServerAddress '{escapedIp}' -DohTemplate '{escapedTemplate}' -AutoUpgrade $true -AllowFallbackToUdp $false -ErrorAction Stop }}";
            var res = ProcessRunner.RunPowerShellSync(ps, 8000);
            if (res.ExitCode == 0) return true;

            var netshRes = ProcessRunner.RunSync("netsh", $"dns add encryption server={ip} dohtemplate={template} autoupgrade=yes udpfallback=no", 6000);
            return netshRes.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static readonly HashSet<string> BuiltInWindows11DohIps = new(StringComparer.OrdinalIgnoreCase)
    {
        "1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001",
        "8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844",
        "9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"
    };

    internal static bool IsBuiltInWindows11DohServer(string ip)
        => !string.IsNullOrWhiteSpace(ip) && BuiltInWindows11DohIps.Contains(ip.Trim());

    private static void DeleteDohBestEffort(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return;
        try
        {
            var escapedIp = ip.Trim().Replace("'", "''");
            if (IsBuiltInWindows11DohServer(ip))
            {
                // Built-in Windows 11 DoH providers must never be removed; only reset AutoUpgrade back to false.
                ProcessRunner.RunPowerShellSync(
                    $"Set-DnsClientDohServerAddress -ServerAddress '{escapedIp}' -AutoUpgrade $false -AllowFallbackToUdp $false -ErrorAction SilentlyContinue",
                    6000);
            }
            else
            {
                ProcessRunner.RunPowerShellSync(
                    $"Remove-DnsClientDohServerAddress -ServerAddress '{escapedIp}' -Confirm:$false -ErrorAction SilentlyContinue",
                    6000);
            }
        }
        catch
        {
            // Non-fatal on older builds.
        }
    }

    internal static bool HasOptiCoreDnsBackup(string adapterName)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
            return false;

        return BackupStore.GetCustomBackup($"DNS::{adapterName}") != null
            || BackupStore.GetCustomBackup($"DNS6::{adapterName}") != null
            || BackupStore.GetCustomBackup($"DOH::{adapterName}") != null;
    }

    public static bool RevertDnsServers(bool forceResetToDhcp = false)
    {
        var adapter = SystemProfiler.ReadActiveAdapter();
        if (adapter == null) return false;

        bool hadBackup = HasOptiCoreDnsBackup(adapter.Name);
        if (!forceResetToDhcp && !hadBackup)
        {
            AppLogger.Info($"DNS geri alma atlandı ({adapter.Name}): OptiCore ile yapılmış DNS değişikliği yok, mevcut Windows DNS/DoH ayarları korundu.");
            return false;
        }

        var dohIps = BackupStore.PopCustomBackup($"DOH::{adapter.Name}");
        var orig = BackupStore.PopCustomBackup($"DNS::{adapter.Name}");
        var origV6 = BackupStore.PopCustomBackup($"DNS6::{adapter.Name}");

        var origIpv4Set = new HashSet<string>(
            (orig ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        var origIpv6Set = new HashSet<string>(
            (origV6 ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

        var ipsToClean = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(dohIps))
        {
            foreach (var ip in dohIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!forceResetToDhcp && (origIpv4Set.Contains(ip) || origIpv6Set.Contains(ip)))
                    continue;
                ipsToClean.Add(ip);
            }
        }
        else if (forceResetToDhcp)
        {
            foreach (var dnsIp in adapter.DnsServers)
            {
                if (DohTemplates.ContainsKey(dnsIp))
                    ipsToClean.Add(dnsIp);
            }
        }

        foreach (var ip in ipsToClean)
            DeleteDohBestEffort(ip);

        var escapedName = adapter.Name.Replace("'", "''");
        ProcessRunner.RunPowerShellSync($"Set-DnsClientServerAddress -InterfaceAlias '{escapedName}' -ResetServerAddresses");

        if (!forceResetToDhcp || hadBackup)
        {
            if (!string.IsNullOrWhiteSpace(orig))
            {
                var quoted = string.Join(",", orig.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => $"'{s}'"));
                ProcessRunner.RunPowerShellSync($"Set-DnsClientServerAddress -InterfaceAlias '{escapedName}' -ServerAddresses ({quoted})");
            }

            if (!string.IsNullOrWhiteSpace(origV6))
            {
                var quotedV6 = string.Join(",", origV6.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => $"'{s}'"));
                ProcessRunner.RunPowerShellSync($"Set-DnsClientServerAddress -InterfaceAlias '{escapedName}' -ServerAddresses ({quotedV6}) -ErrorAction SilentlyContinue");
            }
        }

        ProcessRunner.RunSync("ipconfig", "/flushdns", 10000);
        AppLogger.Info($"DNS geri alındı ({adapter.Name}): ForceReset={forceResetToDhcp}, HadBackup={hadBackup}");
        return true;
    }

    private static async Task<double> QueryDnsRawUdpAsync(string dnsIp, string domain, CancellationToken ct)
    {
        try
        {
            var packet = BuildDnsQueryPacket(domain);
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = 1500;
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(packet, packet.Length, dnsIp, 53).ConfigureAwait(false);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(1500);
            var receiveTask = udp.ReceiveAsync(timeoutCts.Token).AsTask();
            var result = await receiveTask.ConfigureAwait(false);
            sw.Stop();
            return result.Buffer.Length > 12 ? sw.Elapsed.TotalMilliseconds : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static byte[] BuildDnsQueryPacket(string domain)
    {
        var bytes = new List<byte>
        {
            (byte)Random.Shared.Next(1, 250), (byte)Random.Shared.Next(1, 250), // ID
            0x01, 0x00, // Standard query, recursion desired
            0x00, 0x01, // QDCOUNT = 1
            0x00, 0x00, // ANCOUNT
            0x00, 0x00, // NSCOUNT
            0x00, 0x00  // ARCOUNT
        };

        foreach (var label in domain.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var labelBytes = Encoding.ASCII.GetBytes(label);
            bytes.Add((byte)labelBytes.Length);
            bytes.AddRange(labelBytes);
        }
        bytes.Add(0x00); // root
        bytes.AddRange(new byte[] { 0x00, 0x01 }); // QTYPE = A
        bytes.AddRange(new byte[] { 0x00, 0x01 }); // QCLASS = IN
        return bytes.ToArray();
    }
}
