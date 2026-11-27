using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;

namespace OptiCore.App.Views;

public partial class CleanupView : UserControl
{
    private readonly MainWindow _host;
    private List<CleanCategoryItem> _scannedItems = new();
    private List<BloatwareAppItem> _scannedBloat = new();
    private string _largeFileRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public sealed class StartupRow
    {
        public StartupEntry Entry { get; init; } = null!;
        public string Name => Entry.Name;
        public string Location => Entry.Location;
        public string Command => Entry.Command;
        public bool IsEnabled => Entry.IsEnabled;
        public string StatusLabel => Entry.IsEnabled ? "Açık" : "Kapalı";
    }

    public CleanupView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
    }

    public void InitializeView()
    {
        RefreshRamLabel();
        LargeFileStatusText.Text = $"Hedef klasör: {_largeFileRoot}";
        _ = RefreshStartupListAsync();
        _ = RefreshOptionalServicesAsync();
        _ = RefreshDiskHealthAsync();
    }

    private async Task RefreshDiskHealthAsync()
    {
        var disks = await Task.Run(() => StorageHealthService.GetDiskHealth(_host.Profile));
        DiskHealthGrid.ItemsSource = disks;
    }

    private async void RefreshDiskHealthBtn_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDiskHealthAsync();
    }

    private async void RunTrimBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("SSD TRIM çalıştırılıyor...", async progress =>
        {
            var res = await StorageHealthService.RunSsdTrimAsync(progress);
            await Dispatcher.InvokeAsync(() =>
                DialogService.Toast(
                    res.ExitCode == 0 ? "SSD TRIM başarıyla tamamlandı." : $"TRIM tamamlandı (Çıkış kodu: {res.ExitCode}).",
                    res.ExitCode == 0 ? ToastKind.Success : ToastKind.Warning));
        });
    }

    public void RefreshRamLabel()
    {
        var mem = MemoryCleaner.GetMemoryStatus();
        var s = SettingsStore.Load();
        var last = s.LastRamCleanUtc.HasValue
            ? $"  •  Son temizlik: {s.LastRamCleanUtc.Value.ToLocalTime():HH:mm} ({s.LastRamFreedMb:F0} MB)"
            : "";
        RamStatusText.Text = $"Kullanılan: {mem.UsedGb:F1} / {mem.TotalGb:F1} GB  •  Boş: {mem.AvailableGb:F1} GB (%{mem.AvailablePercent:F0}){last}";
    }

    private async void CleanRamBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("RAM temizleniyor...", async _ =>
        {
            var res = MemoryCleaner.Clean();
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshRamLabel();
                DialogService.Toast(
                    $"RAM temizlendi: {res.FreedMb:F0} MB açıldı (Boş: {res.After.AvailableGb:F2} GB).",
                    ToastKind.Success);
            });
        });
    }

    private async void ScanDiskBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Önbellekler taranıyor...", async _ =>
        {
            _scannedItems = await DiskCleaner.ScanAsync();
            var total = _scannedItems.Sum(i => i.SizeBytes);
            await Dispatcher.InvokeAsync(() =>
            {
                DiskGrid.ItemsSource = null;
                DiskGrid.ItemsSource = _scannedItems;
                DiskTotalText.Text = $"Toplam: {CleanCategoryItem.FormatBytes(total)}";
                CleanDiskBtn.IsEnabled = true;
            });
        });
    }

    private async void CleanDiskBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_scannedItems.Count == 0) return;
        await _host.RunBusyAsync("Seçilen dosyalar temizleniyor...", async _ =>
        {
            var res = await DiskCleaner.CleanAsync(_scannedItems);
            _scannedItems = await DiskCleaner.ScanAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                DiskGrid.ItemsSource = null;
                DiskGrid.ItemsSource = _scannedItems;
                DiskTotalText.Text = $"Kalan: {CleanCategoryItem.FormatBytes(_scannedItems.Sum(i => i.SizeBytes))}";
                DialogService.ShowSuccess(
                    "Disk Temizliği",
                    $"Temizlik tamamlandı.\n\nSilinen: {CleanCategoryItem.FormatBytes(res.DeletedBytes)} ({res.DeletedFiles} dosya)\nAtlanan: {res.SkippedFiles}");
            });
        });
    }

    private async void CleanWinSxSBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!DialogService.Confirm(
            "WinSxS Bileşen Deposu Temizliği",
            "Resmi DISM /StartComponentCleanup komutu çalıştırılacak ve eski Windows güncelleme artıkları temizlenecektir (3–10 GB yer açılabilir).\n\nNot: Temizlenen eski güncellemeler sonradan kaldırılamaz. Devam edilsin mi?"))
            return;

        await _host.RunBusyAsync("WinSxS bileşen deposu temizleniyor (birkaç dakika sürebilir)...", async progress =>
        {
            var res = await DiskCleaner.RunWinSxSCleanupAsync(progress);
            await Dispatcher.InvokeAsync(() =>
                DialogService.Toast(
                    res.ExitCode == 0 ? "WinSxS temizliği başarıyla tamamlandı." : $"WinSxS temizliği tamamlandı (Çıkış kodu: {res.ExitCode}).",
                    res.ExitCode == 0 ? ToastKind.Success : ToastKind.Warning));
        });
    }

    private async void ScanBloatBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Yüklü Windows uygulamaları taranıyor...", async _ =>
        {
            _scannedBloat = await BloatwareCleanerService.ScanInstalledAsync();
            await Dispatcher.InvokeAsync(UpdateBloatUi);
        });
    }

    private async void RemoveBloatBtn_Click(object sender, RoutedEventArgs e)
    {
        var count = _scannedBloat.Count(b => b.IsSelected);
        if (count == 0)
        {
            DialogService.Toast("Kaldırmak için listeden en az bir uygulama seçin.", ToastKind.Warning);
            return;
        }

        if (!DialogService.Confirm(
            "Windows Uygulamalarını Kaldır",
            $"Seçili {count} Windows uygulaması kaldırılacak.\n\nKaldırılan uygulamalar gerekirse Microsoft Store üzerinden yeniden yüklenebilir. Devam edilsin mi?",
            isDanger: true))
            return;

        BloatwareRemoveResult? res = null;
        await _host.RunBusyAsync("Seçili uygulamalar kaldırılıyor...", async progress =>
        {
            res = await BloatwareCleanerService.RemoveSelectedAsync(_scannedBloat, progress);
            _scannedBloat = await BloatwareCleanerService.ScanInstalledAsync();
            await Dispatcher.InvokeAsync(UpdateBloatUi);
        });

        if (res != null)
        {
            var errNote = res.Errors.Count > 0 ? $"\n\nNotlar:\n• {string.Join("\n• ", res.Errors.Take(4))}" : "";
            var msg = $"İşlem tamamlandı.\n\nKaldırılan: {res.RemovedCount}\nKaldırılamayan: {res.FailedCount}{errNote}";
            if (res.FailedCount == 0)
                DialogService.ShowSuccess("Windows Gereksiz Uygulamaları", msg);
            else
                DialogService.ShowWarning("Windows Gereksiz Uygulamaları", msg);
        }
    }

    private void UpdateBloatUi()
    {
        BloatGrid.ItemsSource = null;
        BloatGrid.ItemsSource = _scannedBloat;
        RemoveBloatBtn.IsEnabled = _scannedBloat.Count > 0;
        var recCount = _scannedBloat.Count(b => b.Recommended);
        BloatStatusText.Text = _scannedBloat.Count > 0
            ? $"{_scannedBloat.Count} gereksiz uygulama bulundu ({recCount} önerilen seçili)"
            : "Kaldırılabilir gereksiz Windows uygulaması bulunamadı.";
    }

    private async Task RefreshStartupListAsync()
    {
        var entries = await Task.Run(() => StartupManager.GetStartupEntries());
        StartupGrid.ItemsSource = entries.Select(e => new StartupRow { Entry = e }).ToList();
    }

    private void RefreshStartupBtn_Click(object sender, RoutedEventArgs e) => _ = RefreshStartupListAsync();

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StartupEntry entry } cb) return;
        try
        {
            StartupManager.SetEnabled(entry, cb.IsChecked == true);
            _ = RefreshStartupListAsync();
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Başlangıç Ayarı Hatası", ex.Message);
            _ = RefreshStartupListAsync();
        }
    }

    private void PickLargeFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Büyük Dosya Taraması İçin Klasör Seçin",
            InitialDirectory = _largeFileRoot
        };
        if (dlg.ShowDialog() == true && Directory.Exists(dlg.FolderName))
        {
            _largeFileRoot = dlg.FolderName;
            LargeFileStatusText.Text = $"Hedef klasör: {_largeFileRoot}";
        }
    }

    private async void ScanLargeFilesBtn_Click(object sender, RoutedEventArgs e)
    {
        List<LargeFileItem> found = new();
        await _host.RunBusyAsync("Büyük dosyalar taranıyor (200 MB+)...", async _ =>
        {
            found = await LargeFileScannerService.ScanAsync(_largeFileRoot);
        });

        LargeFilesGrid.ItemsSource = found;
        var total = found.Sum(f => f.SizeBytes);
        LargeFileStatusText.Text = found.Count > 0
            ? $"{_largeFileRoot} • {found.Count} büyük dosya bulundu ({CleanCategoryItem.FormatBytes(total)})"
            : $"{_largeFileRoot} içinde 200 MB üzeri dosya bulunamadı.";
    }

    private void OpenLargeFileLocationBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            DialogService.ShowWarning("Hata", $"Konum açılamadı: {ex.Message}");
        }
    }

    private async void RecycleLargeFileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || !File.Exists(path)) return;
        if (!DialogService.Confirm(
            "Geri Dönüşüm Kutusuna Taşı",
            $"Bu dosya Geri Dönüşüm Kutusuna taşınacak:\n\n{path}\n\nDevam edilsin mi?",
            isDanger: true))
            return;

        try
        {
            LargeFileScannerService.SendToRecycleBin(path);
            var current = (LargeFilesGrid.ItemsSource as IEnumerable<LargeFileItem> ?? Array.Empty<LargeFileItem>())
                .Where(f => !string.Equals(f.FullPath, path, StringComparison.OrdinalIgnoreCase))
                .ToList();
            LargeFilesGrid.ItemsSource = current;
            LargeFileStatusText.Text = $"{_largeFileRoot} • {current.Count} dosya listeleniyor ({CleanCategoryItem.FormatBytes(current.Sum(f => f.SizeBytes))})";
            DialogService.Toast("Dosya Geri Dönüşüm Kutusuna taşındı.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Dosya Taşınamadı", ex.Message);
        }
        await Task.CompletedTask;
    }

    private async Task RefreshOptionalServicesAsync()
    {
        var items = await Task.Run(ServiceAuditService.ScanOptionalServices);
        OptionalServicesGrid.ItemsSource = items;
    }

    private void RefreshOptionalServicesBtn_Click(object sender, RoutedEventArgs e)
        => _ = RefreshOptionalServicesAsync();

    private async void ToggleOptionalServiceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OptionalServiceItem item }) return;
        bool setManual = item.CanSetManual;
        await _host.RunBusyAsync($"{item.DisplayName} güncelleniyor...", _ =>
        {
            ServiceAuditService.ToggleManualMode(item.ServiceName, setManual);
            return Task.CompletedTask;
        });
        await RefreshOptionalServicesAsync();
    }
}
