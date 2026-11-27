using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Services;

namespace OptiCore.App.Views;

public partial class AppsView : UserControl
{
    private readonly MainWindow _host;
    private readonly List<InstalledAppItem> _allApps = new();
    private List<LeftoverFolderItem> _leftovers = new();
    private string _activeFilter = "All";

    public AppsView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
    }

    public void InitializeView() => _ = RefreshAppsAsync();

    private async Task RefreshAppsAsync(bool includeStore = false)
    {
        await _host.RunBusyAsync("Yüklü ve hayalet uygulamalar taranıyor...", async _ =>
        {
            var desktopApps = AppUninstallerService.ScanInstalledAndGhostApps();
            var storeApps = includeStore
                ? await AppUninstallerService.ScanStoreAppsAsync()
                : _allApps.Where(a => a.Kind == AppEntryKind.StoreAppx).ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                _allApps.Clear();
                _allApps.AddRange(desktopApps);
                _allApps.AddRange(storeApps);
                ApplyAppsFilter();
            });
        });
    }

    private void ApplyAppsFilter()
    {
        var query = AppSearchBox.Text.Trim();
        var filtered = _allApps.Where(a =>
        {
            bool matchesQuery = string.IsNullOrEmpty(query)
                || a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || a.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase);

            bool matchesKind = _activeFilter switch
            {
                "Installed" => a.Kind == AppEntryKind.Installed,
                "Ghost" => a.Kind == AppEntryKind.GhostRegistry,
                "Store" => a.Kind == AppEntryKind.StoreAppx,
                _ => true
            };

            return matchesQuery && matchesKind;
        }).ToList();

        AppsGrid.ItemsSource = filtered;
        int ghostCount = _allApps.Count(a => a.Kind == AppEntryKind.GhostRegistry);
        AppsCountText.Text = $"{filtered.Count} / {_allApps.Count} ({ghostCount} hayalet)";
    }

    private void RefreshAppsBtn_Click(object sender, RoutedEventArgs e) => _ = RefreshAppsAsync();

    private void ScanStoreBtn_Click(object sender, RoutedEventArgs e) => _ = RefreshAppsAsync(includeStore: true);

    private void AppSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AppSearchPlaceholder.Visibility = string.IsNullOrEmpty(AppSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyAppsFilter();
    }

    private void FilterPill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _activeFilter = tag;

        var primary = (Style)FindResource("PrimaryButton");
        var secondary = (Style)FindResource("SecondaryButton");
        FilterAllBtn.Style = tag == "All" ? primary : secondary;
        FilterInstalledBtn.Style = tag == "Installed" ? primary : secondary;
        FilterGhostBtn.Style = tag == "Ghost" ? primary : secondary;
        FilterStoreBtn.Style = tag == "Store" ? primary : secondary;

        ApplyAppsFilter();
    }

    private async void UninstallAppBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InstalledAppItem item }) return;
        if (!DialogService.Confirm("Uygulamayı Kaldır", $"'{item.Name}' kaldırılacak. Devam edilsin mi?"))
            return;

        (bool Success, string Message) result = (false, "");
        await _host.RunBusyAsync($"{item.Name} kaldırılıyor...", async _ =>
        {
            result = await AppUninstallerService.RunOfficialUninstallerAsync(item);
        });

        DialogService.Toast(result.Message, result.Success ? ToastKind.Success : ToastKind.Warning);
        await RefreshAppsAsync(includeStore: item.Kind == AppEntryKind.StoreAppx);
    }

    private async void CleanGhostBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InstalledAppItem item }) return;
        if (!DialogService.Confirm(
            "Hayalet Kaydı Temizle",
            $"'{item.Name}' uygulamasının dosyaları diskte bulunamıyor.\nKayıt defterindeki hayalet listeleme kaydı silinsin mi?",
            isDanger: true))
            return;

        await _host.RunBusyAsync("Hayalet kayıt temizleniyor...", _ =>
        {
            AppUninstallerService.RemoveGhostRegistryEntry(item);
            return Task.CompletedTask;
        });

        DialogService.Toast($"Hayalet kayıt silindi: {item.Name}", ToastKind.Success);
        await RefreshAppsAsync();
    }

    private async void ForceRemoveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InstalledAppItem item }) return;
        if (!DialogService.Confirm(
            "Zorla Kaldır",
            $"'{item.Name}' için:\n• Uygulama klasöründeki çalışan işlemler durdurulacak\n• Klasör Geri Dönüşüm Kutusuna taşınacak\n• Kaldırma (Uninstall) kaydı silinecek\n\nDevam edilsin mi?",
            isDanger: true))
            return;

        string msg = "";
        await _host.RunBusyAsync($"{item.Name} zorla kaldırılıyor...", async _ =>
        {
            msg = await AppUninstallerService.ForceRemoveStubbornAppAsync(item);
        });

        DialogService.ShowSuccess("Zorla Kaldırma", msg);
        await RefreshAppsAsync();
    }

    private async void SearchAppLeftoversBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InstalledAppItem item }) return;
        await ScanLeftoversInternalAsync(item.Name);
    }

    private async void ScanLeftoversBtn_Click(object sender, RoutedEventArgs e)
        => await ScanLeftoversInternalAsync(null);

    private async Task ScanLeftoversInternalAsync(string? appFilter)
    {
        await _host.RunBusyAsync("Kaldırılmış uygulama artıkları taranıyor...", async _ =>
        {
            _leftovers = await AppUninstallerService.ScanLeftoverFoldersAsync(appFilter);
        });

        LeftoversGrid.ItemsSource = _leftovers;
        var total = _leftovers.Sum(l => l.SizeBytes);
        LeftoverStatusText.Text = _leftovers.Count > 0
            ? $"{_leftovers.Count} artık klasör bulundu ({CleanCategoryItem.FormatBytes(total)})"
            : "Eşleşen artık uygulama klasörü bulunamadı.";
    }

    private void OpenAppLocationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: InstalledAppItem item } || !Directory.Exists(item.InstallLocation)) return;
        OpenFolderInExplorer(item.InstallLocation);
    }

    private void OpenLeftoverLocationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || !Directory.Exists(path)) return;
        OpenFolderInExplorer(path);
    }

    private void RecycleLeftoverBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: LeftoverFolderItem folder }) return;
        if (!DialogService.Confirm(
            "Artık Klasörü Çöpe Taşı",
            $"Bu klasör Geri Dönüşüm Kutusuna taşınacak:\n\n{folder.FullPath}\nBoyut: {folder.SizeDisplay}\n\nDevam edilsin mi?",
            isDanger: true))
            return;

        try
        {
            AppUninstallerService.RecycleLeftoverFolder(folder.FullPath);
            _leftovers.Remove(folder);
            LeftoversGrid.ItemsSource = _leftovers.ToList();
            LeftoverStatusText.Text = $"{_leftovers.Count} artık klasör listeleniyor ({CleanCategoryItem.FormatBytes(_leftovers.Sum(l => l.SizeBytes))})";
            DialogService.Toast($"{folder.Name} Geri Dönüşüm Kutusuna taşındı.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Klasör Taşınamadı", ex.Message);
        }
    }

    private static void OpenFolderInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            DialogService.ShowWarning("Hata", $"Klasör açılamadı: {ex.Message}");
        }
    }
}
