using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OptiCore.App.Controls;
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
        _ = RefreshStatesAsync();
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
        MessageBox.Show($"'{host}' ping listesine eklendi.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information);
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
        await _host.RunBusyAsync($"En hızlı DNS ({_fastestDns.ProviderName}) uygulanıyor...", async _ =>
        {
            PingTester.ApplyDnsServers(_fastestDns.PrimaryIp, _fastestDns.SecondaryIp);
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                InitializeView();
                MessageBox.Show($"{_fastestDns.ProviderName} ({_fastestDns.PrimaryIp}) uygulandı.", "DNS Güncellendi", MessageBoxButton.OK, MessageBoxImage.Information);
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
                MessageBox.Show(
                    $"Tamamlandı.\n\n1.1.1.1 Ortalama: {b1:F1} ms → {a1:F1} ms\nJitter: {bJ:F1} ms → {aJ:F1} ms",
                    "Ping İyileştirme",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        });
    }

    private void KillNetProcBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: NetProcRow row }) return;
        try { NetworkMonitor.KillProcess(row.Pid); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "İşlem Sonlandırılamadı", MessageBoxButton.OK, MessageBoxImage.Warning); }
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
        catch (Exception ex) { MessageBox.Show(ex.Message, "Güvenlik Duvarı Hatası", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void PauseBgDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Arka plan indirmeleri durduruluyor...", async _ =>
        {
            NetworkMonitor.PauseBackgroundDownloads();
            await Dispatcher.InvokeAsync(() =>
                MessageBox.Show("DoSvc, BITS durduruldu ve Windows Update 7 gün duraklatıldı.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information));
        });
    }

    private async void ResumeBgDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Arka plan indirme hizmetleri geri yükleniyor...", async _ =>
        {
            NetworkMonitor.ResumeBackgroundDownloads();
            await Dispatcher.InvokeAsync(() =>
                MessageBox.Show("Arka plan indirme hizmetleri eski haline getirildi.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information));
        });
    }

    private async void ApplyRecommendedNetBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Önerilen ağ ayarları uygulanıyor...", async _ =>
        {
            RestorePointService.EnsureSessionRestorePoint(out string _rp);
            var hasGames = SettingsStore.Load().MyGameExes.Count > 0;
            foreach (var c in _cards.Where(x => x.Tweak.Risk != TweakRisk.Gelismis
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
                BufferbloatResultText.Foreground = res.Success
                    ? System.Windows.Media.Brushes.White
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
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
                MtuResultText.Foreground = res.Success
                    ? System.Windows.Media.Brushes.White
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
            });
        });
    }
}
