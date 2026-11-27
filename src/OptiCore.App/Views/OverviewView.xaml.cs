using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using OptiCore.App.Infrastructure;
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
    private SystemProofSnapshot? _lastBeforeSnapshot;
    private SystemProofSnapshot? _lastAfterSnapshot;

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
        await RefreshChecklistAsync(force: true);

        if (result != null)
            DialogService.Toast($"{result.DisplayName}: {result.Summary}", ToastKind.Success, 4200);
    }

    private async void GameSessionBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.PrepareForGamingAsync();
        await RefreshChecklistAsync(force: true);
    }

    public void BindProfile(SystemProfile profile)
    {
        SystemBadgeText.Text = profile.IsLaptop ? "Laptop" : "Masaüstü";

        HwCpuName.Text = profile.CpuName;
        var cpuBase = $"{profile.CpuCores} Çekirdek / {profile.CpuThreads} İzlek • {profile.CpuMaxClockMhz} MHz";
        HwCpuMeta.Text = string.IsNullOrEmpty(profile.CpuArchitectureNote)
            ? cpuBase
            : $"{cpuBase}\n{profile.CpuArchitectureNote}";

        var primaryGpu = profile.Gpus.OrderByDescending(g => g.VramBytes).FirstOrDefault();
        var disp = DisplayInfoService.GetDisplayInfo();
        HwGpuName.Text = primaryGpu?.Name ?? "Bulunamadı";
        var rebarPart = profile.ResizableBarEnabled.HasValue
            ? $" • ReBAR: {(profile.ResizableBarEnabled.Value ? "Açık" : "Kapalı")}"
            : "";
        var drvDatePart = primaryGpu?.DriverDate is DateTime gd
            ? $" • Sürücü: {gd:dd.MM.yyyy}"
            : "";
        HwGpuMeta.Text = primaryGpu != null
            ? $"VRAM: {primaryGpu.VramDisplay} • {(disp.Width > 0 ? $"{disp.Width}x{disp.Height} {disp.CurrentHz}Hz" : primaryGpu.DriverVersion)}{rebarPart}{drvDatePart}"
            : "-";

        HwRamName.Text = profile.TotalRamDisplay;
        var genPrefix = string.IsNullOrEmpty(profile.RamGeneration) ? "" : $"{profile.RamGeneration} • ";
        var xmpPart = profile.RamXmpLikelyEnabled.HasValue
            ? (profile.RamXmpLikelyEnabled.Value ? " (XMP/EXPO Aktif)" : " (XMP/EXPO Kapalı?)")
            : "";
        HwRamMeta.Text = profile.RamSpeedMhz > 0
            ? $"{genPrefix}{profile.RamSpeedMhz} MHz{xmpPart}"
            : "Fiziksel Bellek";

        var firstDisk = profile.Disks.FirstOrDefault();
        HwDiskName.Text = firstDisk?.FriendlyName ?? "Sistem Diski";
        HwDiskMeta.Text = firstDisk != null
            ? $"{firstDisk.MediaType} • {firstDisk.SizeDisplay} ({profile.Disks.Count} disk)"
            : (profile.SystemDriveIsSsd ? "SSD" : "HDD");

        HwNetName.Text = profile.ActiveAdapter?.Name ?? "Bağlantı Yok";
        HwNetMeta.Text = profile.ActiveAdapter != null
            ? $"{(profile.ActiveAdapter.IsWifi ? "Wi-Fi" : "Ethernet")} • {profile.ActiveAdapter.SpeedDisplay}"
            : "-";

        var biosPart = profile.BiosReleaseDate is DateTime bd ? $" • BIOS: {bd:dd.MM.yyyy}" : "";
        HwOsName.Text = $"{profile.OsCaption} ({profile.OsBuild}){biosPart}";
        HwPowerMeta.Text = profile.ActivePowerPlanName;
    }

    public void UpdateLiveMetrics(double cpuPct, MemoryStatusSnapshot mem, double? gpuPct, double? pingMs, ThermalSnapshot? thermal = null)
    {
        LiveCpuText.Text = $"{cpuPct:F0}%";
        CpuSparkline.AddSample(cpuPct);

        if (thermal?.CpuTempC is double cpuTemp)
        {
            LiveCpuTempText.Text = cpuTemp >= 90.0 ? $"{cpuTemp:F0}°C Isınma!" : $"{cpuTemp:F0}°C";
            LiveCpuTempText.Foreground = new SolidColorBrush(cpuTemp >= 90.0
                ? Color.FromRgb(239, 68, 68)
                : (cpuTemp >= 80.0 ? Color.FromRgb(245, 158, 11) : Color.FromRgb(141, 150, 168)));
            var srcPart = string.IsNullOrEmpty(thermal.CpuSource) ? "" : $" ({thermal.CpuSource})";
            LiveCpuCard.ToolTip = $"CPU Sıcaklığı: {cpuTemp:F1}°C{srcPart}";
        }
        else
        {
            LiveCpuTempText.Text = "";
        }

        LiveRamText.Text = $"{mem.UsedPercent}%";
        LiveRamDetailText.Text = $"{mem.UsedGb:F1} / {mem.TotalGb:F1} GB";
        RamSparkline.AddSample(mem.UsedPercent);

        double? effectiveGpuPct = gpuPct ?? thermal?.GpuUtilPercent;
        if (effectiveGpuPct.HasValue)
        {
            LiveGpuText.Text = $"{effectiveGpuPct.Value:F0}%";
            GpuSparkline.AddSample(effectiveGpuPct.Value);
        }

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
            var srcPart = string.IsNullOrEmpty(thermal.GpuSource) ? "" : $" [{thermal.GpuSource}]";
            LiveGpuCard.ToolTip = $"GPU Sıcaklığı: {temp:F1}°C{clockPart}{powerPart}{srcPart}";
        }
        else
        {
            LiveGpuTempText.Text = "";
        }

        if (pingMs.HasValue)
        {
            LivePingText.Text = pingMs.Value >= 0 ? $"{pingMs.Value:F0} ms" : "Yok";
            if (pingMs.Value >= 0)
                PingSparkline.AddSample(pingMs.Value);
        }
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
        OneClickPreview? preview = null;
        await _host.RunBusyAsync("Uygulanacak adımlar analiz ediliyor...", _ =>
        {
            preview = OneClickOptimizer.Preview(_host.Profile);
            return Task.CompletedTask;
        });
        if (preview == null) return;

        var previewMsg = new StringBuilder();
        previewMsg.AppendLine($"Uygulanacak yeni ayar: {preview.PendingTweaks.Count} (Zaten hazır: {preview.AlreadyAppliedCount})");
        if (preview.PendingTweaks.Count > 0)
        {
            previewMsg.AppendLine();
            foreach (var t in preview.PendingTweaks.Take(10))
                previewMsg.AppendLine($"• {t.Title} [{t.Risk}]");
            if (preview.PendingTweaks.Count > 10)
                previewMsg.AppendLine($"• ... ve {preview.PendingTweaks.Count - 10} ayar daha");
        }
        previewMsg.AppendLine();
        previewMsg.AppendLine("Ek adımlar:");
        foreach (var ex in preview.ExtraActions)
            previewMsg.AppendLine($"• {ex}");
        previewMsg.AppendLine();
        previewMsg.Append("Devam edilsin mi?");

        if (!DialogService.Confirm("Tek Tıkla Optimizasyon Önizlemesi", previewMsg.ToString()))
            return;

        _lastBeforeSnapshot = await Task.Run(() => BenchmarkSnapshotService.CaptureAsync(_host.Profile));

        var summary = await _host.RunOneClickWithProgressAsync();
        if (summary == null) return;

        await RefreshChecklistAsync(force: true);

        if (!summary.Cancelled)
        {
            _lastAfterSnapshot = await Task.Run(() => BenchmarkSnapshotService.CaptureAsync(_host.Profile));
            ExportProofBtn.Visibility = Visibility.Visible;
        }

        if (!summary.Cancelled && summary.RebootRequiredTitles.Count > 0)
        {
            var reportSummary = _lastBeforeSnapshot != null && _lastAfterSnapshot != null
                ? "\n\n" + BenchmarkSnapshotService.FormatComparisonReport(_lastBeforeSnapshot, _lastAfterSnapshot)
                : "";
            if (DialogService.Confirm(
                "Optimizasyon Tamamlandı",
                $"Optimizasyon tamamlandı ({summary.AppliedTweaksCount} ayar uygulandı, {summary.MemoryResult.FreedMb:F0} MB RAM açıldı).\n\n"
                + $"Yeniden başlatma gerektiren ayarlar:\n• {string.Join("\n• ", summary.RebootRequiredTitles)}"
                + $"{reportSummary}\n\nBilgisayarı şimdi yeniden başlatmak ister misiniz?"))
            {
                RestartComputer();
            }
        }
        else if (!summary.Cancelled && _lastBeforeSnapshot != null && _lastAfterSnapshot != null)
        {
            DialogService.ShowSuccess(
                "Optimizasyon Kanıt Raporu",
                BenchmarkSnapshotService.FormatComparisonReport(_lastBeforeSnapshot, _lastAfterSnapshot));
        }
        else if (!summary.Cancelled)
        {
            DialogService.Toast($"Optimizasyon tamamlandı ({summary.AppliedTweaksCount} ayar, {summary.MemoryResult.FreedMb:F0} MB RAM).", ToastKind.Success);
        }
    }

    private void ExportProofBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lastBeforeSnapshot == null || _lastAfterSnapshot == null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Öncesi / Sonrası Raporu Kaydet",
            Filter = "HTML Rapor (*.html)|*.html|Metin Raporu (*.txt)|*.txt",
            FileName = $"OptiCore-Rapor-{DateTime.Now:yyyyMMdd-HHmm}.html"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            if (dlg.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                File.WriteAllText(dlg.FileName, BenchmarkSnapshotService.FormatComparisonReport(_lastBeforeSnapshot, _lastAfterSnapshot), Encoding.UTF8);
            else
                BenchmarkSnapshotService.ExportHtmlReport(dlg.FileName, _lastBeforeSnapshot, _lastAfterSnapshot);

            DialogService.Toast("Öncesi / Sonrası raporu kaydedildi.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Rapor Kaydedilemedi", ex.Message);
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
                            && t.Id is not "net-wifi-roam-power" and not "net-wifi-bgscan-off"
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
                if (DialogService.Confirm("Yeniden Başlat", "Bilgisayarı şimdi yeniden başlatmak istiyor musunuz?"))
                {
                    SettingsStore.Update(s => s.PendingReboot = false);
                    RestartComputer();
                }
                break;
        }
    }

    private void TroubleshootBtn_Click(object sender, RoutedEventArgs e)
    {
        _host.NavigateToTroubleshooter();
    }

    private void RestartComputer()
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
            DialogService.ShowError("Hata", $"Yeniden başlatma başlatılamadı: {ex.Message}");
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
