using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OptiCore.Core.Infrastructure;

namespace OptiCore.Core.Services;

public sealed record WifiInterfaceInfo(
    bool Connected,
    string InterfaceName,
    string Description,
    string Ssid,
    string Bssid,
    string Band,
    string RadioType,
    string WifiGeneration,
    int Channel,
    bool IsDfsChannel,
    int SignalPercent,
    int? RssiDbm,
    double RxRateMbps,
    double TxRateMbps,
    bool AutoConfigEnabled,
    List<string> Warnings,
    List<string> RouterAdvice,
    bool? RscEnabled = null);

public sealed record WifiChannelUsage(
    string Band,
    int Channel,
    int NetworkCount,
    bool IsCurrentChannel,
    bool IsDfs,
    string SampleSsids)
{
    public string DfsLabel => IsDfs ? "DFS" : "Temiz";
    public string CurrentLabel => IsCurrentChannel ? "Aktif" : "";
}

public sealed record WifiChannelScanResult(
    List<WifiChannelUsage> Channels,
    int TotalNetworksFound,
    string Recommended24Ghz,
    string Recommended5Ghz,
    string Note);

public sealed record RouterSpikeResult(
    bool Success,
    string GatewayIp,
    int Sent,
    int Received,
    double AvgMs,
    long MinMs,
    long MaxMs,
    double JitterMs,
    int SpikeCount,
    double LossPercent,
    string Diagnosis);

public sealed record WifiSavedProfile(
    string Name,
    string InterfaceName,
    bool IsCurrent,
    bool AutoConnect)
{
    public string AutoConnectText => AutoConnect ? "Otomatik" : "Elle";
    public string ActionButtonText => AutoConnect ? "Elle Yap" : "Otomatik Yap";
}

public static class WifiOptimizerService
{
    private static readonly int[] Channels24Ghz = { 1, 6, 11 };
    private static readonly int[] CleanChannels5Ghz = { 36, 40, 44, 48, 149, 153, 157, 161 };

    public static WifiInterfaceInfo GetActiveWifiInfo()
    {
        try
        {
            var res = ProcessRunner.RunSync("netsh", "wlan show interfaces", 5000);
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                return Disconnected();

            var autoRes = ProcessRunner.RunSync("netsh", "wlan show autoconfig", 4000);
            bool autoConfig = IsAutoConfigEnabled(autoRes.StdOut);
            var info = ParseNetshInterfaceOutput(res.StdOut, autoConfig);
            if (!info.Connected) return info;

            var rscEnabled = QueryRscEnabled(info.InterfaceName);
            bool isWifi6OrNewer = info.WifiGeneration.Contains("Wi-Fi 6", StringComparison.OrdinalIgnoreCase)
                || info.WifiGeneration.Contains("Wi-Fi 7", StringComparison.OrdinalIgnoreCase);
            var updatedWarnings = new List<string>(info.Warnings);
            if (rscEnabled == false && isWifi6OrNewer)
            {
                updatedWarnings.Add("Wi-Fi 6/7 kartında RSC kapalı — indirme hızını düşürebilir ve Download Bufferbloat'ı artırabilir; açık bırakılması önerilir.");
            }
            else if (rscEnabled == true && !isWifi6OrNewer)
            {
                updatedWarnings.Add("Eski nesil Wi-Fi kartında RSC açık; anlık takılma yaşıyorsanız Gelişmiş ağ ayarlarından kapatmayı deneyebilirsiniz.");
            }
            return info with { Warnings = updatedWarnings, RscEnabled = rscEnabled };
        }
        catch
        {
            return Disconnected();
        }
    }

    private static bool? QueryRscEnabled(string interfaceName)
    {
        if (string.IsNullOrWhiteSpace(interfaceName)) return null;
        try
        {
            var escaped = interfaceName.Replace("'", "''");
            var res = ProcessRunner.RunPowerShellSync(
                $"Get-NetAdapterRsc -Name '{escaped}' -ErrorAction SilentlyContinue | Select-Object -First 1 | ForEach-Object {{ \"$($_.IPv4Enabled),$($_.IPv6Enabled)\" }}",
                5000);
            var raw = res.StdOut.Trim();
            if (!raw.Contains(',')) return null;
            var parts = raw.Split(',');
            bool v4 = parts[0].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
            bool v6 = parts[1].Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
            return v4 || v6;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsAutoConfigEnabled(string autoConfigOutput)
    {
        if (string.IsNullOrWhiteSpace(autoConfigOutput))
            return true;

        if (autoConfigOutput.Contains("disabled", StringComparison.OrdinalIgnoreCase)
            || autoConfigOutput.Contains("devre dışı", StringComparison.OrdinalIgnoreCase)
            || autoConfigOutput.Contains("devre disi", StringComparison.OrdinalIgnoreCase)
            || autoConfigOutput.Contains("hayır", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    internal static WifiInterfaceInfo ParseNetshInterfaceOutput(string output, bool autoConfigEnabled)
    {
        if (string.IsNullOrWhiteSpace(output))
            return Disconnected();

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = rawLine.IndexOf(':');
            if (colon <= 0) continue;
            var key = rawLine[..colon].Trim();
            var val = rawLine[(colon + 1)..].Trim();
            if (!fields.ContainsKey(key))
                fields[key] = val;
        }

        string GetField(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (fields.TryGetValue(k, out var v)) return v;
            }
            foreach (var kv in fields)
            {
                if (keys.Any(k => kv.Key.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    return kv.Value;
            }
            return "";
        }

        var state = GetField("State", "Durum");
        bool connected = state.Contains("connected", StringComparison.OrdinalIgnoreCase)
            || state.Contains("bağlı", StringComparison.OrdinalIgnoreCase);

        if (!connected)
            return Disconnected();

        var iface = GetField("Name", "Ad");
        var desc = GetField("Description", "Açıklama");
        var ssid = GetField("SSID");
        var bssid = GetField("AP BSSID", "BSSID");
        var band = GetField("Band", "Bant");
        var radio = GetField("Radio type", "Radyo türü");
        var channelStr = GetField("Channel", "Kanal");
        var signalStr = GetField("Signal", "Sinyal");
        var rssiStr = GetField("Rssi");
        var rxStr = GetField("Receive rate", "Alma hızı");
        var txStr = GetField("Transmit rate", "İletim hızı");

        int.TryParse(Regex.Match(channelStr, @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int channel);
        int.TryParse(Regex.Match(signalStr, @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int signalPct);
        int? rssi = int.TryParse(Regex.Match(rssiStr, @"-?\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rVal) ? rVal : null;
        double.TryParse(Regex.Match(rxStr, @"[\d\.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rxMbps);
        double.TryParse(Regex.Match(txStr, @"[\d\.]+").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double txMbps);

        var gen = radio switch
        {
            var r when r.Contains("802.11be", StringComparison.OrdinalIgnoreCase) => "Wi-Fi 7",
            var r when r.Contains("802.11ax", StringComparison.OrdinalIgnoreCase) => "Wi-Fi 6 / 6E",
            var r when r.Contains("802.11ac", StringComparison.OrdinalIgnoreCase) => "Wi-Fi 5",
            var r when r.Contains("802.11n", StringComparison.OrdinalIgnoreCase) => "Wi-Fi 4",
            _ => string.IsNullOrWhiteSpace(radio) ? "-" : radio
        };

        bool is5Ghz = band.Contains("5", StringComparison.OrdinalIgnoreCase) || channel >= 36;
        bool isDfs = is5Ghz && channel is >= 52 and <= 144;

        var warnings = new List<string>();
        if (band.Contains("2.4", StringComparison.OrdinalIgnoreCase) || (channel is >= 1 and <= 14))
        {
            warnings.Add("2.4 GHz bandı Bluetooth ve komşu ağ parazitine açıktır; mümkünse 5 GHz SSID'ye geçin.");
        }
        if (isDfs)
        {
            warnings.Add($"Kanal {channel} bir DFS (radar) kanalıdır; radar algılandığında modem anlık kanal değiştirip ping sıçraması/kopma yapabilir (non-DFS 36–48 veya 149–161 önerilir).");
        }
        if ((rssi.HasValue && rssi.Value < -68) || (signalPct > 0 && signalPct < 65))
        {
            warnings.Add($"Sinyal gücü düşük ({signalPct}%{(rssi.HasValue ? $", {rssi.Value} dBm" : "")}); paket yeniden iletimi (retry) ve jitter artabilir.");
        }
        if (!autoConfigEnabled)
        {
            warnings.Add("Arka plan Wi-Fi ağ taraması duraklatılmış (yeni ağlara bağlanmak için ayarı kapatıp geri açın).");
        }

        var advice = new List<string>
        {
            "Modemde 5 GHz bandı için non-DFS sabit kanal (36, 40, 44, 48 veya 149–161) seçin.",
            "Modem ayarlarında WMM (Wi-Fi Multimedia) açık ve mümkünse SQM / IntelliQoS etkin olsun.",
            "2.4 GHz ve 5 GHz ağ adlarını (SSID) ayırın; PC'de yalnızca 5 GHz için Otomatik Bağlan açık kalsın."
        };

        return new WifiInterfaceInfo(
            true, iface, desc, ssid, bssid, band, radio, gen, channel, isDfs,
            signalPct, rssi, rxMbps, txMbps, autoConfigEnabled, warnings, advice);
    }

    public static Task<WifiChannelScanResult> ScanNearbyChannelsAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var info = GetActiveWifiInfo();
            var res = ProcessRunner.RunSync("netsh", "wlan show networks mode=bssid", 8000);
            return ParseBssidScanOutput(res.StdOut, info.Channel, info.Band);
        }, ct);
    }

    internal static WifiChannelScanResult ParseBssidScanOutput(string output, int currentChannel, string currentBand)
    {
        var counts24 = Channels24Ghz.ToDictionary(c => c, _ => 0);
        var counts5 = CleanChannels5Ghz.ToDictionary(c => c, _ => 0);
        var channelEntries = new Dictionary<(string Band, int Channel), List<string>>();

        string currentSsid = "(Gizli Ağ)";
        string bssidBand = "";
        int totalBssids = 0;

        foreach (var rawLine in (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("SSID ", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var name = line[(colon + 1)..].Trim();
                    currentSsid = string.IsNullOrWhiteSpace(name) ? "(Gizli Ağ)" : name;
                }
                bssidBand = "";
            }
            else if (line.StartsWith("BSSID ", StringComparison.OrdinalIgnoreCase))
            {
                totalBssids++;
                bssidBand = "";
            }
            else if (line.StartsWith("Band", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Bant", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) bssidBand = line[(colon + 1)..].Trim();
            }
            else if (line.StartsWith("Channel", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Kanal", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var m = Regex.Match(line[(colon + 1)..], @"\d+");
                if (!m.Success || !int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ch))
                    continue;

                string band = !string.IsNullOrWhiteSpace(bssidBand)
                    ? bssidBand
                    : (ch <= 14 ? "2.4 GHz" : "5 GHz");

                var key = (band, ch);
                if (!channelEntries.TryGetValue(key, out var ssids))
                {
                    ssids = new List<string>();
                    channelEntries[key] = ssids;
                }
                if (!ssids.Contains(currentSsid, StringComparer.OrdinalIgnoreCase))
                    ssids.Add(currentSsid);

                if (ch <= 14)
                {
                    foreach (var c24 in Channels24Ghz)
                    {
                        if (Math.Abs(c24 - ch) <= 2)
                            counts24[c24]++;
                    }
                }
                else if (counts5.ContainsKey(ch))
                {
                    counts5[ch]++;
                }
            }
        }

        var list = channelEntries
            .Select(kv =>
            {
                bool is5 = kv.Key.Band.Contains("5", StringComparison.OrdinalIgnoreCase) || kv.Key.Channel >= 36;
                bool isDfs = is5 && kv.Key.Channel is >= 52 and <= 144;
                bool isCur = kv.Key.Channel == currentChannel;
                var sample = string.Join(", ", kv.Value.Take(3));
                if (kv.Value.Count > 3) sample += $" (+{kv.Value.Count - 3})";
                return new WifiChannelUsage(kv.Key.Band, kv.Key.Channel, kv.Value.Count, isCur, isDfs, sample);
            })
            .OrderByDescending(c => c.IsCurrentChannel)
            .ThenByDescending(c => c.NetworkCount)
            .ThenBy(c => c.Channel)
            .ToList();

        int best24 = counts24.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
        int best5 = counts5.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;

        string note = totalBssids <= 1
            ? "Windows yalnızca bağlı ağı gösteriyorsa Ayarlar → Gizlilik → Konum izinlerinin açık olduğundan emin olun."
            : $"Toplam {totalBssids} erişim noktası tarandı. En sakin kanallar: 2.4 GHz → {best24}, 5 GHz (non-DFS) → {best5}.";

        return new WifiChannelScanResult(list, totalBssids, best24.ToString(CultureInfo.InvariantCulture), best5.ToString(CultureInfo.InvariantCulture), note);
    }

    public static async Task<RouterSpikeResult> RunRouterSpikeTestAsync(
        int packetCount = 60,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var gw = PingTester.DetectDefaultGateway();
        if (string.IsNullOrWhiteSpace(gw))
        {
            return new RouterSpikeResult(false, "-", 0, 0, 0, 0, 0, 0, 0, 100, "Varsayılan ağ geçidi (modem IP) bulunamadı.");
        }

        var rtts = new List<long>(packetCount);
        using var ping = new Ping();
        var buf = Encoding.ASCII.GetBytes("opticore-wifi-spike-probe-32byte");

        for (int i = 0; i < packetCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(gw, 1000, buf).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                    rtts.Add(reply.RoundtripTime);
            }
            catch { }

            if (i % 10 == 0 || i == packetCount - 1)
                progress?.Report($"Modem ({gw}) taranıyor: {i + 1}/{packetCount} paket...");

            if (i < packetCount - 1)
                await Task.Delay(200, ct).ConfigureAwait(false);
        }

        if (rtts.Count == 0)
            return new RouterSpikeResult(false, gw, packetCount, 0, 0, 0, 0, 0, 0, 100, $"Modeme ({gw}) ping yanıtı alınamadı.");

        double avg = Math.Round(rtts.Average(), 1);
        long min = rtts.Min();
        long max = rtts.Max();

        double jitter = 0;
        if (rtts.Count > 1)
        {
            double sum = 0;
            for (int i = 1; i < rtts.Count; i++)
                sum += Math.Abs(rtts[i] - rtts[i - 1]);
            jitter = Math.Round(sum / (rtts.Count - 1), 1);
        }

        double spikeThreshold = Math.Max(20.0, avg + 15.0);
        int spikes = rtts.Count(r => r >= spikeThreshold);
        double loss = Math.Round((packetCount - rtts.Count) * 100.0 / packetCount, 1);

        string diag;
        if (spikes == 0 && loss == 0 && jitter < 4.0)
            diag = $"Mükemmel yerel Wi-Fi ({avg:F1} ms, Max {max} ms, 0 spike). Olası ping sorununuz modemden sonraki ISS hattındadır.";
        else if (spikes <= 2 && loss == 0)
            diag = $"Hafif dalgalanma ({avg:F1} ms, Max {max} ms, {spikes} spike). Sürücü/arka plan tarama ayarlarını uygulamak faydalı olabilir.";
        else
            diag = $"Yerel Wi-Fi sıçraması tespit edildi ({spikes} spike, Max {max} ms, Kayıp %{loss:F0})! Non-DFS 5 GHz kanala geçin ve Wi-Fi anti-spike ayarlarını uygulayın.";

        return new RouterSpikeResult(true, gw, packetCount, rtts.Count, avg, min, max, jitter, spikes, loss, diag);
    }

    public static List<WifiSavedProfile> GetSavedProfiles()
    {
        var list = new List<WifiSavedProfile>();
        try
        {
            var info = GetActiveWifiInfo();
            var res = ProcessRunner.RunSync("netsh", "wlan show profiles", 5000);
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut))
                return list;

            string currentIface = info.InterfaceName;
            foreach (var rawLine in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = Regex.Match(rawLine, @"^\s*(?:All User Profile|Tüm Kullanıcı Profili|User Profile|Kullanıcı Profili)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;

                var profileName = m.Groups[1].Value.Trim();
                if (string.IsNullOrWhiteSpace(profileName)) continue;

                bool autoConnect = ReadProfileAutoConnect(profileName);
                bool isCur = info.Connected && string.Equals(profileName, info.Ssid, StringComparison.OrdinalIgnoreCase);
                list.Add(new WifiSavedProfile(profileName, currentIface, isCur, autoConnect));
            }
        }
        catch { }

        return list.OrderByDescending(p => p.IsCurrent).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool ReadProfileAutoConnect(string profileName)
    {
        try
        {
            var escaped = profileName.Replace("\"", "");
            var res = ProcessRunner.RunSync("netsh", $"wlan show profile name=\"{escaped}\"", 4000);
            foreach (var line in res.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Contains("Connection mode", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Bağlantı modu", StringComparison.OrdinalIgnoreCase))
                {
                    return line.Contains("auto", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("otomatik", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        catch { }
        return true;
    }

    public static void SetProfileAutoConnect(string interfaceName, string profileName, bool autoConnect)
    {
        var escapedProfile = profileName.Replace("\"", "");
        var mode = autoConnect ? "auto" : "manual";
        var ifacePart = string.IsNullOrWhiteSpace(interfaceName)
            ? ""
            : $" interface=\"{interfaceName.Replace("\"", "")}\"";
        var res = ProcessRunner.RunSync("netsh", $"wlan set profileparameter name=\"{escapedProfile}\"{ifacePart} connectionmode={mode}", 5000);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"Profil güncellenemedi: {res.StdOut.Trim()} {res.StdErr.Trim()}");

        AppLogger.Info($"Wi-Fi profili güncellendi: {profileName} -> {(autoConnect ? "Otomatik" : "Elle")}");
    }

    private static WifiInterfaceInfo Disconnected() => new(
        false, "", "", "", "", "", "", "-", 0, false, 0, null, 0, 0, true,
        new List<string>(), new List<string>());
}
