using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.App.Views;

public partial class OverviewView : UserControl
{
    private readonly MainWindow _host;
    private bool _isRefreshingChecklist;
    private DateTime _lastChecklistUtc = DateTime.MinValue;

    public sealed class ChecklistRow
    {
        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string Detail { get; init; } = "";
        public Brush DotBrush { get; init; } = Brushes.Gray;
        public Visibility FixVisibility { get; init; }
        public string FixButtonText { get; init; } = "Düzelt";
    }

    public OverviewView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        AutoGameBoostCheck.IsChecked = SettingsStore.Load().AutoGameBoostEnabled;
        UpdateGameSessionButton();
        UpdateWorkProfileButtons();
    }

    public void UpdateWorkProfileButtons()
    {
        var active = SettingsStore.Load().ActiveWorkProfile;
        ActiveProfileText.Text = string.IsNullOrWhiteSpace(active) ? "Seçili değil" : $"Aktif: {active}";

        var primaryStyle = (Style)FindResource("PrimaryButton");
        var secondaryStyle = (Style)FindResource("SecondaryButton");

        ProfileGamingBtn.Style = string.Equals(active, "Oyun", StringComparison.OrdinalIgnoreCase) ? primaryStyle : secondaryStyle;
        ProfileDevBtn.Style = string.Equals(active, "Geliştirici", StringComparison.OrdinalIgnoreCase) ? primaryStyle : secondaryStyle;
        ProfileBalancedBtn.Style = string.Equals(active, "Dengeli", StringComparison.OrdinalIgnoreCase) ? primaryStyle : secondaryStyle;
    }

    private async void ProfileModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        var mode = tag switch
        {
            "Gaming" => WorkProfileMode.Gaming,
            "Developer" => WorkProfileMode.Developer,
            _ => WorkProfileMode.Balanced
        };

        WorkProfileResult? result = null;
        await _host.RunBusyAsync("Çalışma profili uygulanıyor...", _ =>
        {
            result = WorkProfileService.ApplyProfile(mode, _host.Profile);
            _host.ReloadProfile();
            return Task.CompletedTask;
        });

        UpdateWorkProfileButtons();
        UpdateGameSessionButton();
        await RefreshChecklistAsync(force: true);

        if (result != null)
            MessageBox.Show(result.Summary, $"Çalışma Profili: {result.DisplayName}", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public void UpdateGameSessionButton()
    {
        GameSessionBtnText.Text = GameBoostService.IsSessionActive
            ? "Oturumu Bitir"
            : "Oyun Oturumu";
    }

    private void AutoGameBoostCheck_Click(object sender, RoutedEventArgs e)
    {
        var enabled = AutoGameBoostCheck.IsChecked == true;
        SettingsStore.Update(s => s.AutoGameBoostEnabled = enabled);
    }

    private async void GameSessionBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.ToggleGameSessionAsync();
        UpdateGameSessionButton();
        await RefreshChecklistAsync();
    }

    public void BindProfile(SystemProfile profile)
    {
        SystemBadgeText.Text = profile.IsLaptop ? "Laptop" : "Masaüstü";

        HwCpuName.Text = profile.CpuName;
        HwCpuMeta.Text = $"{profile.CpuCores} Çekirdek / {profile.CpuThreads} İzlek • {profile.CpuMaxClockMhz} MHz";

        var primaryGpu = profile.Gpus.OrderByDescending(g => g.VramBytes).FirstOrDefault();
        var disp = DisplayInfoService.GetDisplayInfo();
        HwGpuName.Text = primaryGpu?.Name ?? "Bulunamadı";
        HwGpuMeta.Text = primaryGpu != null
            ? $"VRAM: {primaryGpu.VramDisplay} • {(disp.Width > 0 ? $"{disp.Width}x{disp.Height} {disp.CurrentHz}Hz" : primaryGpu.DriverVersion)}"
            : "-";

        HwRamName.Text = profile.TotalRamDisplay;
        HwRamMeta.Text = profile.RamSpeedMhz > 0 ? $"{profile.RamSpeedMhz} MHz" : "Fiziksel Bellek";

        var firstDisk = profile.Disks.FirstOrDefault();
        HwDiskName.Text = firstDisk?.FriendlyName ?? "Sistem Diski";
        HwDiskMeta.Text = firstDisk != null
            ? $"{firstDisk.MediaType} • {firstDisk.SizeDisplay} ({profile.Disks.Count} disk)"
            : (profile.SystemDriveIsSsd ? "SSD" : "HDD");

        HwNetName.Text = profile.ActiveAdapter?.Name ?? "Bağlantı Yok";
        HwNetMeta.Text = profile.ActiveAdapter != null
            ? $"{(profile.ActiveAdapter.IsWifi ? "Wi-Fi" : "Ethernet")} • {profile.ActiveAdapter.SpeedDisplay}"
            : "-";

        HwOsName.Text = $"{profile.OsCaption} ({profile.OsBuild})";
        HwPowerMeta.Text = profile.ActivePowerPlanName;
    }

    public void UpdateLiveMetrics(double cpuPct, MemoryStatusSnapshot mem, double? gpuPct, double? pingMs, ThermalSnapshot? thermal = null)
    {
        LiveCpuText.Text = $"{cpuPct:F0}%";
        LiveRamText.Text = $"{mem.UsedPercent}%";
        LiveRamDetailText.Text = $"{mem.UsedGb:F1} / {mem.TotalGb:F1} GB";
        if (gpuPct.HasValue)
            LiveGpuText.Text = $"{gpuPct.Value:F0}%";
        else if (thermal?.GpuUtilPercent is double smiUtil)
            LiveGpuText.Text = $"{smiUtil:F0}%";

        if (thermal is { Available: true } && thermal.GpuTempC is double temp)
        {
            var clockPart = thermal.GpuClockMhz.HasValue ? $" • {thermal.GpuClockMhz} MHz" : "";
            LiveGpuTempText.Text = thermal.IsThrottlingRisk
                ? $"{temp:F0}°C Isınma!"
                : $"{temp:F0}°C{clockPart}";
            LiveGpuTempText.Foreground = new SolidColorBrush(thermal.IsThrottlingRisk
                ? Color.FromRgb(239, 68, 68)
                : (thermal.IsHot ? Color.FromRgb(245, 158, 11) : Color.FromRgb(141, 150, 168)));
            var powerPart = thermal.GpuPowerWatts.HasValue ? $" • Güç: {thermal.GpuPowerWatts:F1} W" : "";
            LiveGpuCard.ToolTip = $"GPU Sıcaklığı: {temp:F1}°C{clockPart}{powerPart}";
        }
        else
        {
            LiveGpuTempText.Text = "";
        }

        if (pingMs.HasValue)
            LivePingText.Text = pingMs.Value >= 0 ? $"{pingMs.Value:F0} ms" : "Yok";
    }

    public async Task RefreshChecklistAsync(bool force = false)
    {
        if (_isRefreshingChecklist) return;
        if (!force && (DateTime.UtcNow - _lastChecklistUtc).TotalSeconds < 15) return;

        _isRefreshingChecklist = true;
        try
        {
            var netTask = Task.Run(() => App.SharedNetworkMonitor.SampleSecond());
            var gpuTask = GpuMonitor.SampleAsync();
            await Task.WhenAll(netTask, gpuTask);

            var items = await StatusService.EvaluateAsync(_host.Profile, netTask.Result, gpuTask.Result);
            _lastChecklistUtc = DateTime.UtcNow;

            var scoreItems = items.Where(i => i.Key != "reboot").ToList();
            var score = scoreItems.Count == 0 ? 100 : (int)Math.Round(scoreItems.Count(i => i.IsOk) * 100.0 / scoreItems.Count);
            ScoreBadgeText.Text = $"Skor: {score}/100";
            ScoreBadgeText.Foreground = new SolidColorBrush(score >= 80
                ? Color.FromRgb(52, 211, 153)
                : (score >= 50 ? Color.FromRgb(251, 191, 36) : Color.FromRgb(248, 113, 113)));

            ChecklistItems.ItemsSource = items.Select(i => new ChecklistRow
            {
                Key = i.Key,
                Title = i.Title,
                Detail = i.Detail,
                DotBrush = new SolidColorBrush(i.IsOk ? Color.FromRgb(16, 185, 129) : Color.FromRgb(239, 68, 68)),
                FixVisibility = i.CanFix ? Visibility.Visible : Visibility.Collapsed,
                FixButtonText = i.FixButtonText
            }).ToList();
        }
        finally
        {
            _isRefreshingChecklist = false;
        }
    }

    private async void OneClickBtn_Click(object sender, RoutedEventArgs e)
    {
        var summary = await _host.RunOneClickWithProgressAsync();
        if (summary == null) return;

        await RefreshChecklistAsync(force: true);

        if (!summary.Cancelled && summary.RebootRequiredTitles.Count > 0)
        {
            var res = MessageBox.Show(
                $"Optimizasyon tamamlandı ({summary.AppliedTweaksCount} ayar uygulandı, {summary.MemoryResult.FreedMb:F0} MB RAM açıldı).\n\n"
                + $"Yeniden başlatma gerektiren ayarlar:\n• {string.Join("\n• ", summary.RebootRequiredTitles)}\n\nBilgisayarı şimdi yeniden başlatmak ister misiniz?",
                "Optimizasyon Tamamlandı",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (res == MessageBoxResult.Yes)
            {
                RestartComputer();
            }
        }
    }

    private async void RefreshChecklistBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Durum kontrol ediliyor...", _ =>
        {
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        await RefreshChecklistAsync(force: true);
    }

    private async void FixItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;

        switch (key)
        {
            case "ram":
                await _host.RunBusyAsync("RAM temizleniyor...", _ =>
                {
                    MemoryCleaner.Clean();
                    return Task.CompletedTask;
                });
                await RefreshChecklistAsync(force: true);
                break;

            case "bg-net":
                await _host.RunBusyAsync("Arka plan indirmeleri durduruluyor...", _ =>
                {
                    NetworkMonitor.PauseBackgroundDownloads();
                    return Task.CompletedTask;
                });
                await RefreshChecklistAsync(force: true);
                break;

            case "bg-gpu":
                _host.NavigateTo("Gpu");
                break;

            case "power":
                await ApplyByIdsAsync("pc-power-plan");
                break;

            case "gamemode":
                await ApplyByIdsAsync("pc-gamemode", "pc-gamedvr");
                break;

            case "net-tweaks":
                await _host.RunBusyAsync("Ağ ayarları uygulanıyor...", _ =>
                {
                    RestorePointService.EnsureSessionRestorePoint(out string _rp1);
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
                            AppLogger.Warn($"Durum düzeltme ağ ayarı atlandı ({t.Id}): {ex.Message}");
                        }
                    }
                    return Task.CompletedTask;
                });
                await RefreshChecklistAsync(force: true);
                break;

            case "hags":
                await ApplyByIdsAsync("pc-hags");
                break;

            case "telemetry":
                await _host.RunBusyAsync("Telemetri kapatılıyor...", _ =>
                {
                    RestorePointService.EnsureSessionRestorePoint(out string _rp2);
                    foreach (var t in TweakCatalog.ForCategory(TweakCategory.Privacy, _host.Profile))
                    {
                        try
                        {
                            if (t.GetState() != TweakState.Applied) t.Apply();
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn($"Telemetri ayarı atlandı ({t.Id}): {ex.Message}");
                        }
                    }
                    return Task.CompletedTask;
                });
                await RefreshChecklistAsync(force: true);
                break;

            case "startup":
            case "temp":
                _host.NavigateTo("Cleanup");
                break;

            case "display-hz":
                try { Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true }); }
                catch { }
                break;

            case "reboot":
                if (MessageBox.Show("Bilgisayarı şimdi yeniden başlatmak istiyor musunuz?", "Yeniden Başlat", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    SettingsStore.Update(s => s.PendingReboot = false);
                    RestartComputer();
                }
                break;
        }
    }

    private static void RestartComputer()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                Arguments = "/r /t 5",
                WorkingDirectory = Environment.SystemDirectory,
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Yeniden başlatma başlatılamadı: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ApplyByIdsAsync(params string[] ids)
    {
        await _host.RunBusyAsync("Ayar uygulanıyor...", _ =>
        {
            RestorePointService.EnsureSessionRestorePoint(out string _rp3);
            var map = TweakCatalog.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids)
            {
                if (map.TryGetValue(id, out var t)) t.Apply();
            }
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        await RefreshChecklistAsync(force: true);
    }
}
