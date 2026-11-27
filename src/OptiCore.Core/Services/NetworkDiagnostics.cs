using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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

            // Quick connectivity check first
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
