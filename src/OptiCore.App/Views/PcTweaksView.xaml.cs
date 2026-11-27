using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public partial class PcTweaksView : UserControl
{
    private readonly MainWindow _host;
    private readonly List<TweakCardControl> _cards = new();

    public PcTweaksView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        FilterBar.FilterChanged += ApplyFilter;
    }

    public void BuildCards()
    {
        PcTweaksPanel.Children.Clear();
        PrivacyTweaksPanel.Children.Clear();
        _cards.Clear();

        foreach (var t in TweakCatalog.ForCategory(TweakCategory.Pc, _host.Profile))
        {
            var card = new TweakCardControl(t);
            card.StateChanged += ApplyFilter;
            _cards.Add(card);
            PcTweaksPanel.Children.Add(card);
        }

        foreach (var t in TweakCatalog.ForCategory(TweakCategory.Privacy, _host.Profile))
        {
            var card = new TweakCardControl(t);
            card.StateChanged += ApplyFilter;
            _cards.Add(card);
            PrivacyTweaksPanel.Children.Add(card);
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        FilterBar.ApplyFilter(_cards);
        PcSectionHeader.Visibility = PcTweaksPanel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
        PrivacySectionHeader.Visibility = PrivacyTweaksPanel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public void RefreshStates()
    {
        _ = RefreshStatesAsync();
    }

    public async Task RefreshStatesAsync()
    {
        await Task.WhenAll(_cards.Select(c => c.RefreshStateAsync()));
        ApplyFilter();
        await RefreshHealthCardAsync();
    }

    private async Task RefreshHealthCardAsync()
    {
        var h = await Task.Run(() => SystemHealthService.Collect());
        var vbsText = h.VbsEnabled == true ? "Açık" : (h.VbsEnabled == false ? "Kapalı" : "-");
        var hvciText = h.HvciMemoryIntegrityEnabled == true ? "Açık" : (h.HvciMemoryIntegrityEnabled == false ? "Kapalı" : "-");
        var pfText = h.PageFileAllocatedMb > 0 ? $"{h.PageFileUsedMb}/{h.PageFileAllocatedMb} MB" : "Oto";
        var hiberText = h.HibernationEnabled ? "Açık" : "Kapalı";

        HealthSummaryText.Text =
            $"VBS: {vbsText}  |  HVCI: {hvciText}  |  Pagefile: {pfText}  |  Hibernation: {hiberText}";
    }

    private void OpenCoreIsolationBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("windowsdefender://coreisolation") { UseShellExecute = true });
        }
        catch
        {
            DialogService.ShowInfo("OptiCore", "Windows Güvenliği → Cihaz Güvenliği → Çekirdek Yalıtımı menüsünden açabilirsiniz.");
        }
    }

    private async void ApplyRecommendedBtn_Click(object sender, RoutedEventArgs e)
    {
        int appliedCount = 0;
        var skipped = new List<string>();

        await _host.RunBusyAsync("Önerilen ayarlar uygulanıyor...", async _ =>
        {
            RestorePointService.EnsureSessionRestorePoint(out string _rp);
            foreach (var card in _cards.Where(c => c.Tweak.Risk != TweakRisk.Gelismis
                && !c.Tweak.Id.Equals("pc-bg-apps", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    if (card.Tweak.GetState() != TweakState.Applied)
                    {
                        card.Tweak.Apply();
                        appliedCount++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Önerilen PC ayarı atlandı ({card.Tweak.Id}): {ex.Message}");
                    skipped.Add($"{card.Tweak.Title}: {ex.Message}");
                }
            }
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(RefreshStates);
        });

        if (skipped.Count == 0)
        {
            DialogService.Toast($"Önerilen PC ayarları uygulandı ({appliedCount} yeni ayar).", ToastKind.Success);
        }
        else
        {
            DialogService.ShowWarning(
                "Kısmen Tamamlandı",
                $"Önerilen PC ayarları uygulandı ({appliedCount} yeni ayar).\n\nYetki/sistem koruması nedeniyle atlanan ayarlar:\n• {string.Join("\n• ", skipped)}");
        }
    }

    private async void RevertAllBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!DialogService.Confirm("Geri Al", "Bu sayfadaki tüm ayarlar eski haline getirilecek. Onaylıyor musunuz?", isDanger: true))
            return;

        int revertedCount = 0;
        var skipped = new List<string>();

        await _host.RunBusyAsync("Ayarlar geri alınıyor...", async _ =>
        {
            foreach (var card in _cards)
            {
                try
                {
                    if (card.Tweak.GetState() == TweakState.Applied || BackupStore.HasBackupForTweak(card.Tweak.Id))
                    {
                        card.Tweak.Revert();
                        revertedCount++;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"PC ayarı geri alma atlandı ({card.Tweak.Id}): {ex.Message}");
                    skipped.Add($"{card.Tweak.Title}: {ex.Message}");
                }
            }
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(RefreshStates);
        });

        if (skipped.Count == 0)
            DialogService.Toast($"Sayfadaki ayarlar geri alındı ({revertedCount} ayar).", ToastKind.Info);
        else
            DialogService.ShowWarning("Kısmen Geri Alındı", $"{revertedCount} ayar geri alındı, atlananlar:\n• {string.Join("\n• ", skipped)}");
    }
}
