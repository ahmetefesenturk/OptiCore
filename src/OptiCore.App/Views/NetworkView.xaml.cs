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
        WifiSummaryText.Text =
            $"{w.Ssid}  •  {w.WifiGeneration} ({w.Band})  •  Kanal {w.Channel}{dfsTag}  •  Sinyal: %{w.SignalPercent}{rssiPart}  •  Rx/Tx: {w.RxRateMbps:F0}/{w.TxRateMbps:F0} Mbps  •  {scanTag}";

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
            PingTester.RevertDnsServers();
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(InitializeView);
        });
    }

    private async void ImprovePingBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Ağ ayarları uygulanıyor ve ping karşılaştırılıyor...", async progress =>
        {
            var before = await PingTester.RunDefaultSuiteAsync(10);
            progress.Report("Ağ optimizasyonları uygulanıyor...");
            RestorePointService.EnsureSessionRestorePoint(out string _rp);
            var hasGames = SettingsStore.Load().MyGameExes.Count > 0;
            foreach (var t in TweakCatalog.ForCategory(TweakCategory.Network, _host.Profile)
                .Where(t => t.Risk != TweakRisk.Gelismis
                    && t.Id is not "net-wifi-roam-power" and not "net-wifi-bgscan-off"
                    && (hasGames || !t.Id.Equals("net-qos-gaming", StringComparison.OrdinalIgnoreCase))))
            {
                try
                {
                    if (t.GetState() != TweakState.Applied) t.Apply();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Ağ ayarı atlandı ({t.Id}): {ex.Message}");
                }
            }
            ProcessRunner.RunSync("ipconfig", "/flushdns", 8000);

            progress.Report("Sonraki ping ölçülüyor...");
            var after = await PingTester.RunDefaultSuiteAsync(10);

            await Dispatcher.InvokeAsync(() =>
            {
                PingGrid.ItemsSource = after;
                _ = RefreshStatesAsync();
                var b1 = before.FirstOrDefault()?.AvgMs ?? 0;
                var a1 = after.FirstOrDefault()?.AvgMs ?? 0;
                var bJ = before.FirstOrDefault()?.JitterMs ?? 0;
                var aJ = after.FirstOrDefault()?.JitterMs ?? 0;
                DialogService.ShowSuccess(
                    "Ping İyileştirme",
                    $"Tamamlandı.\n\n1.1.1.1 Ortalama: {b1:F1} ms → {a1:F1} ms\nJitter: {bJ:F1} ms → {aJ:F1} ms");
            });
        });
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
                && x.Tweak.Id is not "net-wifi-roam-power" and not "net-wifi-bgscan-off"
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
