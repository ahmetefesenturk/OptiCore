using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OptiCore.App.Controls;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.App.Views;

public partial class GpuGamesView : UserControl
{
    private readonly MainWindow _host;
    private readonly List<TweakCardControl> _cards = new();
    private List<GameSuggestion> _lastSuggestions = new();

    public sealed class GpuProcRow
    {
        public int Pid { get; init; }
        public string ProcessName { get; init; } = "";
        public string ExePath { get; init; } = "";
        public double GpuPercent { get; init; }
        public double DedicatedVramMb { get; init; }
        public string GpuPreferenceText { get; init; } = "";
        public string StatusText { get; init; } = "";
        public bool CanControl { get; init; }
        public bool HasPath => !string.IsNullOrWhiteSpace(ExePath);
    }

    public sealed record MyGameRow(string FileName, string FullPath, bool CompatOverride = false);

    public GpuGamesView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        FilterBar.FilterChanged += ApplyFilter;
    }

    public void InitializeView()
    {
        var gpus = _host.Profile.Gpus;
        GpuHeaderText.Text = gpus.Count > 0
            ? string.Join("  |  ", gpus.Select(g => $"{g.Name} ({g.VramDisplay})"))
            : "Ekran kartı bilgisi okunamadı";

        VendorAdviceText.Text = BuildVendorAdvice(_host.Profile);

        GpuTweaksPanel.Children.Clear();
        DevTweaksPanel.Children.Clear();
        _cards.Clear();

        foreach (var t in TweakCatalog.ForCategory(TweakCategory.Gpu, _host.Profile))
        {
            var c = new TweakCardControl(t);
            c.StateChanged += ApplyFilter;
            _cards.Add(c);
            GpuTweaksPanel.Children.Add(c);
        }

        foreach (var t in TweakCatalog.ForCategory(TweakCategory.Dev, _host.Profile))
        {
            var c = new TweakCardControl(t);
            c.StateChanged += ApplyFilter;
            _cards.Add(c);
            DevTweaksPanel.Children.Add(c);
        }

        RefreshMyGamesAndFolders();
        ApplyFilter();
        _ = RefreshTweakStatesAsync();
        _ = RefreshGpuProcessesAsync();
    }

    private async Task RefreshTweakStatesAsync()
    {
        await Task.WhenAll(_cards.Select(c => c.RefreshStateAsync()));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        FilterBar.ApplyFilter(_cards);
        GpuSectionHeader.Visibility = GpuTweaksPanel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string BuildVendorAdvice(SystemProfile profile)
    {
        var sb = new StringBuilder();
        if (profile.HasNvidiaGpu)
            sb.AppendLine("NVIDIA: 3D Ayarları → Güç yönetimi 'Maksimum performansı tercih et', Düşük gecikme 'Açık' (oyunda Reflex varsa Reflex kullanın).");
        if (profile.HasAmdGpu)
            sb.AppendLine("AMD: Adrenalin → Radeon Anti-Lag 'Etkin', stabil kare süresi için Radeon Chill/Boost 'Kapalı'.");
        if (profile.HasIntelGpu)
            sb.AppendLine("Intel: Graphics Command Center → Güç planı 'Maksimum Performans'.");
        if (sb.Length == 0)
            sb.AppendLine("Ekran kartı kontrol panelinizden oyunlar için Güç Yönetimini 'Maksimum Performans' seçin.");
        return sb.ToString().TrimEnd();
    }

    public async Task RefreshGpuProcessesAsync()
    {
        var sample = await GpuMonitor.SampleAsync();
        ApplyGpuSample(sample);
    }

    private void RefreshMyGamesAndFolders()
    {
        var s = SettingsStore.Load();
        MyGamesGrid.ItemsSource = s.MyGameExes
            .Select(p => new MyGameRow(Path.GetFileName(p), p, GpuMonitor.GetGameCompatOverride(p)))
            .ToList();
        DevFoldersList.ItemsSource = s.DefenderExclusionFolders.ToList();
        DevFoldersBorder.Visibility = s.DefenderExclusionFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleGameCompat_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: string path } cb) return;
        try
        {
            bool enable = cb.IsChecked == true;
            GpuMonitor.SetGameCompatOverride(path, enable);
            DialogService.Toast(
                enable ? $"FSO/DPI optimizasyonu açıldı: {Path.GetFileName(path)}" : $"FSO/DPI optimizasyonu geri alındı: {Path.GetFileName(path)}",
                ToastKind.Success,
                2500);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Hata", ex.Message);
            RefreshMyGamesAndFolders();
        }
    }

    private async void RefreshGpuBtn_Click(object sender, RoutedEventArgs e)
    {
        GpuSampleResult? sample = null;
        await _host.RunBusyAsync("GPU kullanımı ölçülüyor...", async _ =>
        {
            sample = await GpuMonitor.SampleAsync();
        });
        if (sample != null)
            ApplyGpuSample(sample);
    }

    private void ApplyGpuSample(GpuSampleResult sample)
    {
        if (!sample.Supported)
        {
            GpuStatusBubble.Tip = "Bu sistemde Windows GPU Engine performans sayaçları desteklenmiyor.";
            GpuProcGrid.ItemsSource = Array.Empty<GpuProcRow>();
            return;
        }

        GpuStatusBubble.Tip = $"Toplam anlık GPU kullanımı: %{sample.TotalGpuPercent:F1}. Arka plan uygulamalarını kapatabilir veya güç tasarrufu GPU'suna atayabilirsiniz.";
        GpuProcGrid.ItemsSource = sample.Processes.Select(p => new GpuProcRow
        {
            Pid = p.Pid,
            ProcessName = p.ProcessName,
            ExePath = p.ExePath,
            GpuPercent = p.GpuPercent,
            DedicatedVramMb = p.DedicatedVramMb,
            GpuPreferenceText = p.GpuPreferenceText,
            StatusText = p.IsFlaggedBackground ? "Arka Plan" : (p.IsProtected ? "Korumalı" : "Normal"),
            CanControl = !p.IsProtected
        }).ToList();
    }

    private void KillGpuProcBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GpuProcRow row }) return;
        try
        {
            NetworkMonitor.KillProcess(row.Pid);
            _ = RefreshGpuProcessesAsync();
        }
        catch (Exception ex)
        {
            DialogService.ShowWarning("Hata", ex.Message);
        }
    }

    private void AssignEcoGpuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GpuProcRow row }) return;
        try
        {
            GpuMonitor.SetGpuPreference(row.ExePath, highPerformance: false);
            DialogService.Toast($"{row.ProcessName} güç tasarrufu GPU'suna atandı.", ToastKind.Success);
            _ = RefreshGpuProcessesAsync();
        }
        catch (Exception ex)
        {
            DialogService.ShowWarning("Hata", ex.Message);
        }
    }

    private void AddGameExeBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Oyun Çalıştırılabilir Dosyasını (.exe) Seçin",
            Filter = "Uygulamalar (*.exe)|*.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            GpuMonitor.AddGameToMyGames(dlg.FileName);
            RefreshMyGamesAndFolders();
        }
    }

    private async void ScanSteamBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Steam, Epic, Riot ve Xbox kütüphaneleri taranıyor...", async _ =>
        {
            var found = GpuMonitor.DetectAllInstalledGames();
            _lastSuggestions = found;
            await Dispatcher.InvokeAsync(() =>
            {
                SteamSuggestionsGrid.ItemsSource = found;
                SteamSuggestionsPanel.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (found.Count == 0)
                    DialogService.Toast("Yüklü oyun bulunamadı.", ToastKind.Info);
                else
                    DialogService.Toast($"{found.Count} yüklü oyun bulundu.", ToastKind.Success);
            });
        });
    }

    private void AddAllSuggestionsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSuggestions.Count == 0) return;
        foreach (var g in _lastSuggestions)
        {
            try { GpuMonitor.AddGameToMyGames(g.ExePath); } catch { }
        }
        RefreshMyGamesAndFolders();
    }

    private void AddSteamSuggestionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path }) return;
        GpuMonitor.AddGameToMyGames(path);
        RefreshMyGamesAndFolders();
    }

    private void RemoveGameBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path }) return;
        GpuMonitor.RemoveGameFromMyGames(path);
        RefreshMyGamesAndFolders();
    }

    private void AddDevFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Proje Klasörü Seçin (Unity / Unreal / VS)"
        };
        if (dlg.ShowDialog() == true)
        {
            SettingsStore.Update(s =>
            {
                if (!s.DefenderExclusionFolders.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase))
                    s.DefenderExclusionFolders.Add(dlg.FolderName);
            });
            RefreshMyGamesAndFolders();
        }
    }

    private void RemoveDevFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string folder }) return;
        SettingsStore.Update(s => s.DefenderExclusionFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)));
        RefreshMyGamesAndFolders();
    }
}
