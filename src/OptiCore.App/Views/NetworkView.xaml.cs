using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OptiCore.App.Controls;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.App.Views;

public partial class NetworkView : UserControl
{
    private readonly MainWindow _host;
    private readonly List<TweakCardControl> _cards = new();
    private DnsBenchmarkResult? _fastestDns;
    private int? _recommendedMtu;

    public sealed class NetProcRow
    {
        public int Pid { get; init; }
        public string ProcessName { get; init; } = "";
        public string ExePath { get; init; } = "";
        public double DownloadKbPerSec { get; init; }
        public double UploadKbPerSec { get; init; }
        public bool IsBlockedByFirewall { get; init; }
        public bool CanControl { get; init; }
        public string StatusTag { get; init; } = "";
        public string BlockButtonText => IsBlockedByFirewall ? "Engeli Kaldır" : "Engelle";
    }

    public NetworkView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        FilterBar.FilterChanged += ApplyFilter;
    }

    public void InitializeView()
    {
        var adapter = _host.Profile.ActiveAdapter;
        AdapterSummaryText.Text = adapter != null
            ? $"{adapter.Name} ({adapter.SpeedDisplay})  •  DNS: {(adapter.DnsServers.Length > 0 ? string.Join(", ", adapter.DnsServers) : "Otomatik")}"
            : "Etkin ağ bağdaştırıcısı bulunamadı";

        ImprovePingBtn.Content = adapter?.IsWifi == true
            ? (LocalizationManager.IsEnglish ? "Smart Wi-Fi & Ping Optimize" : "Wi-Fi & Ping'i Akıllı Optimize Et")
            : (LocalizationManager.IsEnglish ? "Smart Network & Ping Optimize" : "Ağ & Ping'i Akıllı Optimize Et");

        NetMonitorBubble.Tip = App.SharedNetworkMonitor.IsSpeedMeasured
            ? "ETW çekirdek ağ izleyici aktif (anlık KB/sn). Sekmeden çıkınca otomatik durur."
            : "ETW hız ölçümü kullanılamıyor; yalnızca aktif bağlantılar listeleniyor.";

        NetTweaksPanel.Children.Clear();
        _cards.Clear();
        foreach (var t in TweakCatalog.ForCategory(TweakCategory.Network, _host.Profile))
        {
            var card = new TweakCardControl(t);
            card.StateChanged += ApplyFilter;
            _cards.Add(card);
            NetTweaksPanel.Children.Add(card);
        }
        ApplyFilter();
        RefreshWifiCard();
        _ = RefreshStatesAsync();
    }

    private void RefreshWifiCard()
    {
        if (_host.Profile.ActiveAdapter?.IsWifi != true)
        {
            WifiCard.Visibility = Visibility.Collapsed;
            return;
        }

        WifiCard.Visibility = Visibility.Visible;
        var w = WifiOptimizerService.GetActiveWifiInfo();
        if (!w.Connected)
        {
            WifiSummaryText.Text = "Wi-Fi bağlantısı algılanamadı.";
            WifiWarningsText.Visibility = Visibility.Collapsed;
            WifiAdviceText.Text = "";
            return;
        }

        var rssiPart = w.RssiDbm.HasValue ? $" ({w.RssiDbm} dBm)" : "";
        var dfsTag = w.IsDfsChannel ? " [DFS]" : "";
        var scanTag = w.AutoConfigEnabled ? "Tarama: Açık" : "Tarama: Duraklatıldı";
        bool isWifi6OrNewer = w.WifiGeneration.Contains("Wi-Fi 6", StringComparison.OrdinalIgnoreCase)
            || w.WifiGeneration.Contains("Wi-Fi 7", StringComparison.OrdinalIgnoreCase);
        var rscTag = w.RscEnabled switch
        {
            true when isWifi6OrNewer => "RSC: Açık (Wi-Fi 6 Önerilen)",
            true => "RSC: Açık",
            false when isWifi6OrNewer => "RSC: Kapalı (Uyarı)",
            false => "RSC: Kapalı",
            null => "RSC: -"
        };
        WifiSummaryText.Text =
            $"{w.Ssid}  •  {w.WifiGeneration} ({w.Band})  •  Kanal {w.Channel}{dfsTag}  •  Sinyal: %{w.SignalPercent}{rssiPart}  •  Rx/Tx: {w.RxRateMbps:F0}/{w.TxRateMbps:F0} Mbps  •  {rscTag}  •  {scanTag}";

        ToggleBgScanBtn.Content = w.AutoConfigEnabled ? "Tarama Spike'ını Kapat" : "Wi-Fi Taramasını Geri Aç";

        if (w.Warnings.Count > 0)
        {
            WifiWarningsText.Text = "Uyarı: " + string.Join(" | ", w.Warnings);
            WifiWarningsText.Visibility = Visibility.Visible;
        }
        else
        {
            WifiWarningsText.Visibility = Visibility.Collapsed;
        }

        WifiAdviceText.Text = "Öneri: " + string.Join(" • ", w.RouterAdvice);
    }

    private void ApplyFilter() => FilterBar.ApplyFilter(_cards);

    public async Task RefreshStatesAsync()
    {
        await Task.WhenAll(_cards.Select(c => c.RefreshStateAsync()));
        ApplyFilter();
    }

    public void UpdateLiveProcesses(List<NetworkProcessUsage> sample)
    {
        NetProcGrid.ItemsSource = sample.Select(p =>
        {
            var tags = new List<string>();
            if (p.IsFlaggedBackground) tags.Add("Arka Plan");
            if (p.IsBlockedByFirewall) tags.Add("Engelli");
            if (p.IsProtected) tags.Add("Korumalı");
            if (!p.SpeedMeasured) tags.Add("hız ölçülemedi");

            return new NetProcRow
            {
                Pid = p.Pid,
                ProcessName = p.ProcessName,
                ExePath = p.ExePath,
                DownloadKbPerSec = p.DownloadKbPerSec,
                UploadKbPerSec = p.UploadKbPerSec,
                IsBlockedByFirewall = p.IsBlockedByFirewall,
                CanControl = !p.IsProtected,
                StatusTag = tags.Count > 0 ? string.Join(", ", tags) : "Normal"
            };
        }).ToList();
    }

    private async void RunPingBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Ping & jitter ölçülüyor...", async _ =>
        {
            var res = await PingTester.RunDefaultSuiteAsync(20);
            await Dispatcher.InvokeAsync(() => PingGrid.ItemsSource = res);
        });
    }

    private async void RunGameRegionsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Avrupa oyun bölgeleri ping ölçülüyor...", async _ =>
        {
            var res = await PingTester.RunGameRegionsSuiteAsync(10);
            await Dispatcher.InvokeAsync(() => PingGrid.ItemsSource = res);
        });
    }

    private void AddHostBtn_Click(object sender, RoutedEventArgs e)
    {
        var host = CustomHostInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(host)) return;
        SettingsStore.Update(s =>
        {
            if (!s.CustomPingHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                s.CustomPingHosts.Add(host);
        });
        CustomHostInput.Clear();
        DialogService.Toast($"'{host}' ping listesine eklendi.", ToastKind.Success);
    }

    private async void RunDnsBenchBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("DNS sağlayıcıları ölçülüyor...", async _ =>
        {
            var res = await PingTester.BenchmarkDnsAsync();
            _fastestDns = res.FirstOrDefault(r => r.Reachable);
            await Dispatcher.InvokeAsync(() =>
            {
                DnsGrid.ItemsSource = res;
                ApplyFastestDnsBtn.IsEnabled = _fastestDns != null;
            });
        });
    }

    private async void ApplyFastestDnsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fastestDns == null) return;
        bool enableDoh = EnableDohCheck.IsChecked == true;
        await _host.RunBusyAsync($"En hızlı DNS ({_fastestDns.ProviderName}) uygulanıyor...", async _ =>
        {
            PingTester.ApplyDnsServers(_fastestDns.PrimaryIp, _fastestDns.SecondaryIp, enableDoh);
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                InitializeView();
                DialogService.Toast($"{_fastestDns.ProviderName} ({_fastestDns.PrimaryIp}) uygulandı{(enableDoh ? " + DoH" : "")}.", ToastKind.Success);
            });
        });
    }

    private async void RevertDnsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Orijinal DNS'e dönülüyor...", async _ =>
        {
            PingTester.RevertDnsServers(forceResetToDhcp: true);
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(InitializeView);
        });
    }

    private async void ImprovePingBtn_Click(object sender, RoutedEventArgs e)
    {
        bool isWifi = _host.Profile.ActiveAdapter?.IsWifi == true;
        var initialAdapterName = _host.Profile.ActiveAdapter?.Name;
        var appliedIds = new List<string>();
        bool cleanedWifiNagle = false;
        bool restoredWifiRsc = false;
        string mtuSummary = "";
        PingTargetResult? beforeGw = null;
        PingTargetResult? afterGw = null;
        PingTargetResult? beforeNet = null;
        PingTargetResult? afterNet = null;
        var notes = new List<string>();

        await _host.RunBusyAsync(
            isWifi ? "Wi-Fi & ping akıllı optimizasyonu çalışıyor..." : "Ağ & ping akıllı optimizasyonu çalışıyor...",
            async progress =>
            {
                var gwIp = PingTester.DetectDefaultGateway();

                progress.Report("Öncesi modem & internet pingi ölçülüyor...");
                if (!string.IsNullOrWhiteSpace(gwIp))
                    beforeGw = await PingTester.PingHostAsync("Modem", gwIp, count: 12);
                beforeNet = await PingTester.PingHostAsync("Cloudflare", "1.1.1.1", count: 12);

                RestorePointService.EnsureSessionRestorePoint(out string _rp);
                var byId = TweakCatalog.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

                static async Task WaitForActiveAdapterAsync(string? expectedName, int maxMs = 6000)
                {
                    int elapsed = 0;
                    while (elapsed < maxMs)
                    {
                        var cur = SystemProfiler.ReadActiveAdapter();
                        if (cur != null && (string.IsNullOrEmpty(expectedName)
                            || cur.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase)))
                        {
                            return;
                        }
                        await Task.Delay(500);
                        elapsed += 500;
                    }
                }

                bool needsSettle = false;

                // Heal harmful wired-only Nagle tweak if user is on Wi-Fi
                if (isWifi && byId.TryGetValue("net-nagle", out var nagleTweak)
                    && (nagleTweak.GetState() == TweakState.Applied || BackupStore.HasBackupForTweak("net-nagle")))
                {
                    try
                    {
                        nagleTweak.Revert();
                        cleanedWifiNagle = true;
                        AppLogger.Info("Wi-Fi bağlantısı nedeniyle zararlı TcpAckFrequency/Nagle ayarı otomatik temizlendi.");
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"Wi-Fi Nagle temizleme atlandı: {ex.Message}");
                    }
                }

                // Heal RSC back ON for Wi-Fi 6 throughput & Download Bufferbloat protection
                if (isWifi && byId.TryGetValue("net-rsc-off", out var rscTweak)
                    && (rscTweak.GetState() == TweakState.Applied || BackupStore.HasBackupForTweak("net-rsc-off")))
                {
                    try
                    {
                        rscTweak.Revert();
                        restoredWifiRsc = true;
                        needsSettle = true;
                        AppLogger.Info("Wi-Fi 6 indirme hızı ve Download Bufferbloat koruması için RSC otomatik yeniden açıldı.");
                        progress.Report("Wi-Fi RSC yeniden açılıyor, bağdaştırıcı bekleniyor...");
                        await WaitForActiveAdapterAsync(initialAdapterName, 6000);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"Wi-Fi RSC geri açma atlandı: {ex.Message}");
                    }
                }

                var targetIds = isWifi
                    ? new[] { "net-throttling", "net-psched", "net-tcp-global", "net-dns-neg-cache", "net-wifi-power-max", "net-wifi-pref-5ghz", "net-wifi-roam-power" }
                    : new[] { "net-throttling", "net-psched", "net-tcp-global", "net-dns-neg-cache", "net-nagle", "net-adapter-power", "net-eee-off", "net-rsc-off" };

                foreach (var id in targetIds)
                {
                    if (!byId.TryGetValue(id, out var tweak) || !tweak.Applicable(_host.Profile))
                        continue;

                    progress.Report($"Uygulanıyor: {tweak.Title}...");
                    try
                    {
                        if (tweak.GetState() != TweakState.Applied)
                        {
                            tweak.Apply();
                            appliedIds.Add(id);
                            if (id is "net-rsc-off" or "net-wifi-roam-power" or "net-wifi-pref-5ghz")
                            {
                                needsSettle = true;
                                progress.Report("Ağ bağdaştırıcısının yeniden bağlanması bekleniyor...");
                                await WaitForActiveAdapterAsync(initialAdapterName, 6000);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        notes.Add($"{tweak.Title}: {ex.Message}");
                        AppLogger.Warn($"Akıllı ağ ayarı atlandı ({id}): {ex.Message}");
                    }
                }

                if (needsSettle)
                {
                    progress.Report("Wi-Fi / ağ sürücüsünün tam oturması bekleniyor (2 sn)...");
                    await Task.Delay(2000);
                }

                progress.Report("En uygun MTU test ediliyor...");
                try
                {
                    var mtuRes = await NetworkDiagnostics.FindOptimalMtuAsync();
                    if (mtuRes.Success && mtuRes.OptimalMtu >= 1280 && mtuRes.OptimalMtu != mtuRes.CurrentMtu)
                    {
                        NetworkDiagnostics.ApplyMtu(mtuRes.OptimalMtu);
                        appliedIds.Add("net-mtu");
                        mtuSummary = $"\n• MTU Optimize Edildi: {mtuRes.CurrentMtu} → {mtuRes.OptimalMtu}";
                    }
                    else if (mtuRes.Success)
                    {
                        mtuSummary = $"\n• MTU Kontrolü: {mtuRes.CurrentMtu} (zaten en uygun)";
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"MTU adımı atlandı: {ex.Message}");
                }

                ProcessRunner.RunSync("ipconfig", "/flushdns", 8000);

                progress.Report("Sonraki modem & internet pingi ölçülüyor...");
                if (!string.IsNullOrWhiteSpace(gwIp))
                    afterGw = await PingTester.PingHostAsync("Modem", gwIp, count: 12);
                afterNet = await PingTester.PingHostAsync("Cloudflare", "1.1.1.1", count: 12);
            });

        _host.ReloadProfile();
        RefreshWifiCard();
        await RefreshStatesAsync();
        if (afterNet != null)
        {
            var rows = new List<PingTargetResult>();
            if (afterGw != null) rows.Add(afterGw);
            rows.Add(afterNet);
            PingGrid.ItemsSource = rows;
        }

        if (beforeNet == null || afterNet == null) return;

        var gwLine = beforeGw != null && afterGw != null
            ? $"• Modem ({beforeGw.Host}): {beforeGw.AvgMs:F1} ms (Jitter {beforeGw.JitterMs:F1}) → {afterGw.AvgMs:F1} ms (Jitter {afterGw.JitterMs:F1})\n"
            : "";
        var netLine =
            $"• İnternet (1.1.1.1): {beforeNet.AvgMs:F1} ms (Jitter {beforeNet.JitterMs:F1}, Kayıp %{beforeNet.LossPercent:F0}) → {afterNet.AvgMs:F1} ms (Jitter {afterNet.JitterMs:F1}, Kayıp %{afterNet.LossPercent:F0})";
        var nagleLine = cleanedWifiNagle ? "\n• Wi-Fi için zararlı eski Nagle/TcpAckFrequency ayarı temizlendi." : "";
        var rscLine = restoredWifiRsc ? "\n• Wi-Fi 6 indirme hızı ve düşük bufferbloat için RSC yeniden açıldı." : "";
        var noteLine = notes.Count > 0 ? $"\n\nAtlananlar: {string.Join("; ", notes.Take(2))}" : "";

        bool worsened = appliedIds.Count > 0 && (
            afterNet.Received == 0
            || (beforeNet.Received > 0 && afterNet.AvgMs > beforeNet.AvgMs + 12.0)
            || afterNet.LossPercent > beforeNet.LossPercent + 8.0);

        if (worsened)
        {
            var revertConfirm = DialogService.Confirm(
                "Bağlantı Kötüleşmesi Algılandı",
                $"{gwLine}{netLine}{nagleLine}{rscLine}{mtuSummary}\n\nSon ölçüm öncekine göre daha kötü görünüyor. Bu işlemde uygulanan {appliedIds.Count} değişiklik hemen geri alınsın mı?",
                isDanger: true);
            if (revertConfirm)
            {
                await _host.RunBusyAsync("Yapılan ağ değişiklikleri geri alınıyor...", _ =>
                {
                    foreach (var id in Enumerable.Reverse(appliedIds))
                    {
                        try { TroubleshooterService.RevertChangeById(id); } catch { }
                    }
                    return Task.CompletedTask;
                });
                _host.ReloadProfile();
                RefreshWifiCard();
                await RefreshStatesAsync();
                DialogService.Toast("Yapılan ağ değişiklikleri güvenle geri alındı.", ToastKind.Info);
            }
            return;
        }

        DialogService.ShowSuccess(
            isWifi ? "Wi-Fi & Ping Akıllı Optimizasyonu" : "Ağ & Ping Akıllı Optimizasyonu",
            $"Tamamlandı ({appliedIds.Count} yeni optimizasyon uygulandı).\n\n{gwLine}{netLine}{nagleLine}{rscLine}{mtuSummary}{noteLine}");
    }

    private void KillNetProcBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: NetProcRow row }) return;
        try { NetworkMonitor.KillProcess(row.Pid); }
        catch (Exception ex) { DialogService.ShowWarning("İşlem Sonlandırılamadı", ex.Message); }
    }

    private void ToggleBlockProcBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: NetProcRow row }) return;
        try
        {
            var exeName = string.IsNullOrEmpty(row.ExePath) ? $"{row.ProcessName}.exe" : Path.GetFileName(row.ExePath);
            if (row.IsBlockedByFirewall)
                NetworkMonitor.UnblockProcessOutbound(exeName);
            else
                NetworkMonitor.BlockProcessOutbound(row.ExePath, row.ProcessName);
        }
        catch (Exception ex) { DialogService.ShowWarning("Güvenlik Duvarı Hatası", ex.Message); }
    }

    private async void PauseBgDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Arka plan indirmeleri durduruluyor...", async _ =>
        {
            NetworkMonitor.PauseBackgroundDownloads();
            await Dispatcher.InvokeAsync(() =>
                DialogService.Toast("DoSvc, BITS durduruldu ve Windows Update 7 gün duraklatıldı.", ToastKind.Success));
        });
    }

    private async void ResumeBgDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Arka plan indirme hizmetleri geri yükleniyor...", async _ =>
        {
            NetworkMonitor.ResumeBackgroundDownloads();
            await Dispatcher.InvokeAsync(() =>
                DialogService.Toast("Arka plan indirme hizmetleri eski haline getirildi.", ToastKind.Info));
        });
    }

    private async void ApplyRecommendedNetBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Önerilen ağ ayarları uygulanıyor...", async _ =>
        {
            RestorePointService.EnsureSessionRestorePoint(out string _rp);
            var hasGames = SettingsStore.Load().MyGameExes.Count > 0;
            foreach (var c in _cards.Where(x => x.Tweak.Risk != TweakRisk.Gelismis
                && x.Tweak.Id is not "net-rsc-off"
                    and not "net-wifi-roam-power"
                    and not "net-wifi-pref-5ghz"
                    and not "net-wifi-bgscan-off"
                && (hasGames || !x.Tweak.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    if (c.Tweak.GetState() != TweakState.Applied) c.Tweak.Apply();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Önerilen ağ ayarı atlandı ({c.Tweak.Id}): {ex.Message}");
                }
            }
        });
        await RefreshStatesAsync();
    }

    private async void RunBufferbloatBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Bufferbloat ölçülüyor...", async progress =>
        {
            var res = await NetworkDiagnostics.RunBufferbloatTestAsync(progress);
            await Dispatcher.InvokeAsync(() =>
            {
                BufferbloatResultText.Text = $"Bufferbloat: {res.SummaryText}";
                BufferbloatResultText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    res.Success ? "TextPrimaryBrush" : "WarningBrush");
            });
        });
    }

    private async void FindMtuBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("En iyi MTU aranıyor...", async _ =>
        {
            var res = await NetworkDiagnostics.FindOptimalMtuAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                MtuResultText.Text = $"MTU: {res.SummaryText}";
                MtuResultText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    res.Success ? "TextPrimaryBrush" : "WarningBrush");
                if (res.Success && res.OptimalMtu >= 1280)
                {
                    _recommendedMtu = res.OptimalMtu;
                    ApplyMtuBtn.IsEnabled = res.OptimalMtu != res.CurrentMtu;
                }
            });
        });
    }

    private async void ApplyMtuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_recommendedMtu.HasValue) return;
        int targetMtu = _recommendedMtu.Value;
        await _host.RunBusyAsync($"MTU ({targetMtu}) uygulanıyor...", _ =>
        {
            NetworkDiagnostics.ApplyMtu(targetMtu);
            return Task.CompletedTask;
        });
        ApplyMtuBtn.IsEnabled = false;
        DialogService.Toast($"MTU değeri {targetMtu} olarak uygulandı (yedek alındı).", ToastKind.Success);
    }

    private async void RevertMtuBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Orijinal MTU geri yükleniyor...", _ =>
        {
            NetworkDiagnostics.RevertMtu();
            return Task.CompletedTask;
        });
        DialogService.Toast("Kayıtlı orijinal MTU geri yüklendi.", ToastKind.Info);
    }

    private async void CheckIpStackBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("IPv4 / IPv6 bağlantısı ölçülüyor...", async _ =>
        {
            var res = await NetworkDiagnostics.CheckIpStackHealthAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                IpStackResultText.Text = res.SummaryText;
                IpStackResultText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    res.Ipv4Ok ? "TextPrimaryBrush" : "WarningBrush");
            });
        });
    }

    private async void RunTracerouteBtn_Click(object sender, RoutedEventArgs e)
    {
        var host = string.IsNullOrWhiteSpace(TraceHostInput.Text) ? "1.1.1.1" : TraceHostInput.Text.Trim();
        await _host.RunBusyAsync($"{host} rotası izleniyor...", async _ =>
        {
            var hops = await NetworkDiagnostics.RunTracerouteAsync(host);
            await Dispatcher.InvokeAsync(() => TraceGrid.ItemsSource = hops);
        });
    }

    private void RefreshWifiInfoBtn_Click(object sender, RoutedEventArgs e)
    {
        RefreshWifiCard();
        DialogService.Toast("Wi-Fi bağlantı bilgileri yenilendi.", ToastKind.Info, 2200);
    }

    private async void ToggleBgScanBtn_Click(object sender, RoutedEventArgs e)
    {
        var bgTweak = TweakCatalog.All.FirstOrDefault(t => t.Id.Equals("net-wifi-bgscan-off", StringComparison.OrdinalIgnoreCase));
        if (bgTweak == null) return;

        bool pausing = bgTweak.GetState() != TweakState.Applied;
        await _host.RunBusyAsync(pausing ? "Arka plan Wi-Fi taraması duraklatılıyor..." : "Arka plan Wi-Fi taraması açılıyor...", _ =>
        {
            if (pausing)
                bgTweak.Apply();
            else
                bgTweak.Revert();
            return Task.CompletedTask;
        });
        RefreshWifiCard();
        await RefreshStatesAsync();
        DialogService.Toast(
            pausing
                ? "Arka plan Wi-Fi ağ taraması duraklatıldı (60 sn spike önleyici aktif)."
                : "Arka plan Wi-Fi ağ taraması tekrar açıldı.",
            ToastKind.Success,
            2800);
    }

    private async void RunRouterSpikeBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Modem spike testi başlatılıyor (yaklaşık 15 sn)...", async progress =>
        {
            var res = await WifiOptimizerService.RunRouterSpikeTestAsync(60, progress);
            await Dispatcher.InvokeAsync(() =>
            {
                RouterSpikeResultText.Text = $"Modem ({res.GatewayIp}): {res.Diagnosis}";
                RouterSpikeResultText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    res.SpikeCount == 0 && res.LossPercent == 0 ? "SuccessBrush" : "WarningBrush");
                RouterSpikeResultText.Visibility = Visibility.Visible;
            });
        });
    }

    private async void ScanWifiChannelsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Çevredeki Wi-Fi kanalları taranıyor...", async _ =>
        {
            var scan = await WifiOptimizerService.ScanNearbyChannelsAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                WifiChannelsNoteText.Text = scan.Note;
                WifiChannelsGrid.ItemsSource = scan.Channels;
                WifiChannelsPanel.Visibility = Visibility.Visible;
            });
        });
    }

    private async void RefreshWifiProfilesBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Kayıtlı Wi-Fi profilleri okunuyor...", async _ =>
        {
            var profiles = WifiOptimizerService.GetSavedProfiles();
            await Dispatcher.InvokeAsync(() =>
            {
                WifiProfilesGrid.ItemsSource = profiles;
                WifiProfilesPanel.Visibility = profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
        });
    }

    private async void ToggleWifiProfileAutoConnectBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WifiSavedProfile profile }) return;
        try
        {
            bool nextAuto = !profile.AutoConnect;
            WifiOptimizerService.SetProfileAutoConnect(profile.InterfaceName, profile.Name, nextAuto);
            var refreshed = WifiOptimizerService.GetSavedProfiles();
            WifiProfilesGrid.ItemsSource = refreshed;
            DialogService.Toast($"'{profile.Name}' artık {(nextAuto ? "Otomatik" : "Elle")} bağlanacak.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Wi-Fi Profil Hatası", ex.Message);
        }
        await Task.CompletedTask;
    }
}
