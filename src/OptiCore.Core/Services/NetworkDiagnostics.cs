using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record BufferbloatResult(
    bool Success,
    double IdleAvgMs,
    double LoadedAvgMs,
    double AddedLatencyMs,
    double DownloadMbps,
    string Grade,
    string SummaryText);

public sealed record MtuTestResult(
    bool Success,
    int CurrentMtu,
    int OptimalMtu,
    string Target,
    string SummaryText);

public sealed record TracerouteHop(
    int Hop,
    string Address,
    double AvgMs,
    double LossPercent,
    string Role)
{
    public string LatencyDisplay => LossPercent >= 100.0 ? "*" : $"{AvgMs:F1} ms";
    public string LossDisplay => $"{LossPercent:F0}%";
}

public sealed record IpStackHealthResult(
    bool Ipv4Ok,
    double Ipv4Ms,
    bool Ipv6Ok,
    double Ipv6Ms,
    string SummaryText);

public static class NetworkDiagnostics
{
    public static async Task<BufferbloatResult> RunBufferbloatTestAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            progress?.Report("Boşta ping ölçülüyor (10 paket)...");
            var idleRes = await PingTester.PingHostAsync("Cloudflare", "1.1.1.1", count: 10, ct).ConfigureAwait(false);
            if (idleRes.Received == 0)
            {
                return new BufferbloatResult(false, 0, 0, 0, 0, "-", "1.1.1.1 adresine erişilemedi. İnternet bağlantınızı kontrol edin.");
            }

            progress?.Report("Yük altında indirme + eşzamanlı ping ölçülüyor (6 sn)...");
            var loadedRtts = new List<long>();
            long totalBytes = 0;

            using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            loadCts.CancelAfter(TimeSpan.FromSeconds(6));

            var sw = Stopwatch.StartNew();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

            var downloadTask = Task.Run(async () =>
            {
                try
                {
                    using var resp = await http.GetAsync(
                        "https://speed.cloudflare.com/__down?bytes=25000000",
                        HttpCompletionOption.ResponseHeadersRead,
                        loadCts.Token).ConfigureAwait(false);

                    if (!resp.IsSuccessStatusCode) return;

                    await using var stream = await resp.Content.ReadAsStreamAsync(loadCts.Token).ConfigureAwait(false);
                    var buf = new byte[32768];
                    while (!loadCts.IsCancellationRequested)
                    {
                        var read = await stream.ReadAsync(buf, loadCts.Token).ConfigureAwait(false);
                        if (read <= 0) break;
                        Interlocked.Add(ref totalBytes, read);
                    }
                }
                catch (OperationCanceledException) { }
                catch { }
            }, CancellationToken.None);

            var pingTask = Task.Run(async () =>
            {
                using var ping = new Ping();
                var payload = Encoding.ASCII.GetBytes("opticore-bufferbloat-test-pad000");
                await Task.Delay(300, CancellationToken.None).ConfigureAwait(false);
                while (!loadCts.IsCancellationRequested && !downloadTask.IsCompleted)
                {
                    try
                    {
                        var reply = await ping.SendPingAsync("1.1.1.1", 1200, payload).ConfigureAwait(false);
                        if (reply.Status == IPStatus.Success)
                            loadedRtts.Add(reply.RoundtripTime);
                    }
                    catch { }
                    try { await Task.Delay(250, loadCts.Token).ConfigureAwait(false); }
                    catch { break; }
                }
            }, CancellationToken.None);

            await Task.WhenAll(downloadTask, pingTask).ConfigureAwait(false);
            sw.Stop();

            if (totalBytes == 0 || loadedRtts.Count == 0)
            {
                return new BufferbloatResult(
                    false,
                    idleRes.AvgMs,
                    0,
                    0,
                    0,
                    "-",
                    "Yük testi için indirme sunucusuna ulaşılamadı (çevrimdışı veya güvenlik duvarı engeli).");
            }

            var loadedAvg = Math.Round(loadedRtts.Average(), 1);
            var added = Math.Round(Math.Max(0, loadedAvg - idleRes.AvgMs), 1);
            var mbps = Math.Round((totalBytes * 8.0) / (sw.Elapsed.TotalSeconds * 1_000_000.0), 1);

            var (grade, advice) = added switch
            {
                < 5 => ("A+", "Mükemmel! Yük altında neredeyse hiç ping artışı (bufferbloat) yok."),
                < 30 => ("A", "Çok iyi. İndirme sırasında gecikme artışı düşük seviyede."),
                < 60 => ("B", "Orta. Oyun sırasında arka plan indirmelerini duraklatmanız önerilir."),
                < 200 => ("C", "Yüksek bufferbloat! Evde başka indirme varken ping sıçraması olur; modem SQM/QoS önerilir."),
                < 400 => ("D", "Ciddi bufferbloat. Oyun oynarken diğer indirmeleri mutlaka durdurun."),
                _ => ("F", "Çok yüksek bufferbloat! Modemde QoS/SQM açılması şiddetle önerilir.")
            };

            return new BufferbloatResult(
                true,
                idleRes.AvgMs,
                loadedAvg,
                added,
                mbps,
                grade,
                $"Derece {grade} • Boşta: {idleRes.AvgMs:F1} ms → Yükte: {loadedAvg:F1} ms (+{added:F1} ms) • Hız: {mbps:F1} Mbps. {advice}");
        }
        catch (Exception ex)
        {
            return new BufferbloatResult(false, 0, 0, 0, 0, "-", $"Bufferbloat testi başarısız: {ex.Message}");
        }
    }

    public static async Task<MtuTestResult> FindOptimalMtuAsync(string target = "1.1.1.1", CancellationToken ct = default)
    {
        int currentMtu = ReadCurrentMtu();
        try
        {
            using var ping = new Ping();
            var options = new PingOptions(64, dontFragment: true);

            var probe = await ping.SendPingAsync(target, 1200, new byte[1200], options).ConfigureAwait(false);
            if (probe.Status != IPStatus.Success)
            {
                return new MtuTestResult(false, currentMtu, 0, target, $"Mevcut MTU: {currentMtu}. {target} adresine parçalanmasız ping başarısız oldu.");
            }

            int low = 1200;
            int high = 1472;
            int bestPayload = 1200;

            while (low <= high)
            {
                ct.ThrowIfCancellationRequested();
                int mid = (low + high) / 2;
                var buf = new byte[mid];
                var reply = await ping.SendPingAsync(target, 1200, buf, options).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                {
                    bestPayload = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            int optimalMtu = bestPayload + 28; // 20B IP + 8B ICMP header
            var note = optimalMtu == currentMtu
                ? "Mevcut MTU zaten en uygun değerde."
                : $"Önerilen MTU: {optimalMtu} (Mevcut: {currentMtu}).";
            return new MtuTestResult(true, currentMtu, optimalMtu, target, $"En İyi MTU: {optimalMtu} (Maks. yük: {bestPayload} B). {note}");
        }
        catch (Exception ex)
        {
            return new MtuTestResult(false, currentMtu, 0, target, $"MTU testi hatası: {ex.Message}");
        }
    }

    public static void ApplyMtu(int mtu)
    {
        if (mtu is < 1280 or > 1500)
            throw new ArgumentOutOfRangeException(nameof(mtu), "MTU değeri 1280 ile 1500 arasında olmalıdır.");

        var adapter = SystemProfiler.ReadActiveAdapter()
            ?? throw new InvalidOperationException("Etkin ağ bağdaştırıcısı bulunamadı.");

        int currentMtu = ReadCurrentMtu();
        BackupStore.EnsureCustomBackup(
            $"MTU::{adapter.Name}",
            currentMtu.ToString(CultureInfo.InvariantCulture),
            "net-mtu",
            $"Önceki MTU ({adapter.Name})");

        var escapedName = adapter.Name.Replace("\"", "");
        var res = ProcessRunner.RunSync("netsh", $"interface ipv4 set subinterface \"{escapedName}\" mtu={mtu} store=persistent", 10000);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"MTU uygulanamadı: {res.StdOut.Trim()} {res.StdErr.Trim()}");

        AppLogger.Info($"MTU güncellendi ({adapter.Name}): {currentMtu} -> {mtu}");
    }

    public static void RevertMtu()
    {
        var adapter = SystemProfiler.ReadActiveAdapter();
        if (adapter == null) return;

        var orig = BackupStore.PopCustomBackup($"MTU::{adapter.Name}");
        if (string.IsNullOrWhiteSpace(orig) || !int.TryParse(orig, NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetMtu))
            return;

        var escapedName = adapter.Name.Replace("\"", "");
        ProcessRunner.RunSync("netsh", $"interface ipv4 set subinterface \"{escapedName}\" mtu={targetMtu} store=persistent", 10000);
        AppLogger.Info($"MTU geri alındı ({adapter.Name}): {targetMtu}");
    }

    public static async Task<List<TracerouteHop>> RunTracerouteAsync(
        string host = "1.1.1.1",
        int maxHops = 18,
        CancellationToken ct = default)
    {
        var hops = new List<TracerouteHop>();
        var buffer = Encoding.ASCII.GetBytes("opticore-trace-hop-32bytes-pad0");
        using var ping = new Ping();

        for (int ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var opts = new PingOptions(ttl, dontFragment: false);
            var rtts = new List<double>();
            string? hopAddr = null;
            bool reachedTarget = false;

            for (int probe = 0; probe < 3; probe++)
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    var reply = await ping.SendPingAsync(host, 1000, buffer, opts).ConfigureAwait(false);
                    sw.Stop();

                    if (reply.Status is IPStatus.Success or IPStatus.TtlExpired)
                    {
                        hopAddr ??= reply.Address?.ToString();
                        rtts.Add(reply.RoundtripTime > 0 ? reply.RoundtripTime : Math.Round(sw.Elapsed.TotalMilliseconds, 1));
                        if (reply.Status == IPStatus.Success)
                            reachedTarget = true;
                    }
                }
                catch { }
            }

            double loss = Math.Round((3 - rtts.Count) * 100.0 / 3.0, 0);
            double avg = rtts.Count > 0 ? Math.Round(rtts.Average(), 1) : 0;
            string role = reachedTarget
                ? "Hedef Sunucu"
                : (ttl == 1 ? "Modem / Router" : "ISS / Omurga");

            hops.Add(new TracerouteHop(ttl, hopAddr ?? "*", avg, loss, role));
            if (reachedTarget)
                break;
        }

        return hops;
    }

    public static async Task<IpStackHealthResult> CheckIpStackHealthAsync(CancellationToken ct = default)
    {
        var v4 = await PingTester.PingHostAsync("IPv4", "1.1.1.1", count: 4, ct).ConfigureAwait(false);
        var v6 = await PingTester.PingHostAsync("IPv6", "2606:4700:4700::1111", count: 4, ct).ConfigureAwait(false);

        bool v4Ok = v4.Received > 0;
        bool v6Ok = v6.Received > 0;

        string summary;
        if (v4Ok && v6Ok)
        {
            summary = v6.AvgMs > v4.AvgMs + 25.0
                ? $"IPv4: {v4.AvgMs:F1} ms • IPv6: {v6.AvgMs:F1} ms (Uyarı: IPv6 rotası IPv4'ten yavaş)"
                : $"IPv4: {v4.AvgMs:F1} ms • IPv6: {v6.AvgMs:F1} ms (Her ikisi sağlıklı)";
        }
        else if (v4Ok)
        {
            summary = $"IPv4: {v4.AvgMs:F1} ms • IPv6: Bağlantı yok (Yalnızca IPv4 — sorun yok)";
        }
        else
        {
            summary = "IPv4 ve IPv6 erişimi doğrulanamadı.";
        }

        return new IpStackHealthResult(v4Ok, v4.AvgMs, v6Ok, v6.AvgMs, summary);
    }

    private static int ReadCurrentMtu()
    {
        try
        {
            var iface = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));
            return iface?.GetIPProperties().GetIPv4Properties()?.Mtu ?? 1500;
        }
        catch
        {
            return 1500;
        }
    }
}
