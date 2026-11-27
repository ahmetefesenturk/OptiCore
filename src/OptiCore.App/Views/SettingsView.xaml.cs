using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.App.Views;

public partial class SettingsView : UserControl
{
    private readonly MainWindow _host;

    public SettingsView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
    }

    public void RefreshBackups()
    {
        LogPathText.Text = $"Günlük: {AppPaths.LogFile}";
        MinimizeToTrayCheck.IsChecked = SettingsStore.Load().MinimizeToTrayEnabled;
        _ = RefreshBackupsAsync();
        _ = RefreshRuntimesAsync();
    }

    private async Task RefreshBackupsAsync()
    {
        var list = await Task.Run(() => BackupStore.GetAllBackups());
        BackupsGrid.ItemsSource = list;
    }

    private async Task RefreshRuntimesAsync()
    {
        var r = await Task.Run(() => RuntimeCheckService.CheckInstalledRuntimes());
        var x64 = r.HasVcRedistX64 ? $"Var ({r.VcX64Version})" : "Eksik";
        var x86 = r.HasVcRedistX86 ? $"Var ({r.VcX86Version})" : "Eksik";
        var dx = r.HasDirectX9 ? "Var" : "Eksik";
        var wg = r.WingetAvailable ? "Hazır" : "Yok";
        RuntimeSummaryText.Text = $"VC++ x64: {x64}  |  x86: {x86}  |  DirectX 9: {dx}  |  winget: {wg}";
    }

    private void MinimizeToTrayCheck_Click(object sender, RoutedEventArgs e)
    {
        var enabled = MinimizeToTrayCheck.IsChecked == true;
        SettingsStore.Update(s => s.MinimizeToTrayEnabled = enabled);
    }

    private async void ExportProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "OptiCore Profili Kaydet",
            Filter = "JSON Profil (*.json)|*.json",
            FileName = "OptiCore-Profil.json"
        };
        if (dlg.ShowDialog() == true)
        {
            OptiCoreExportProfile? exported = null;
            await _host.RunBusyAsync("Profil dışa aktarılıyor...", _ =>
            {
                exported = ProfilePortabilityService.ExportProfile(dlg.FileName, _host.Profile);
                return Task.CompletedTask;
            });
            if (exported != null)
                MessageBox.Show($"Profil kaydedildi ({exported.AppliedTweakIds.Count} ayar).", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void ImportProfileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "OptiCore Profili Seç",
            Filter = "JSON Profil (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true) return;

        var allowAdv = MessageBox.Show(
            "Profil içindeki Gelişmiş ayarlar da uygulansın mı?",
            "Profil İçe Aktar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

        await _host.RunBusyAsync("Profil uygulanıyor...", async _ =>
        {
            var res = ProfilePortabilityService.ImportProfile(dlg.FileName, _host.Profile, allowAdv);
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshBackups();
                MessageBox.Show(
                    $"Profil uygulandı.\n• Uygulanan: {res.AppliedCount}\n• Atlanan gelişmiş: {res.SkippedAdvancedCount}\n• Uyumsuz: {res.SkippedInapplicableCount}",
                    "OptiCore",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        });
    }

    private async void ScanWingetBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Paketler taranıyor...", async _ =>
        {
            var items = await RuntimeCheckService.CheckWingetUpgradesAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                WingetGrid.ItemsSource = items;
                UpgradeWingetBtn.IsEnabled = items.Count > 0;
                if (items.Count == 0)
                    MessageBox.Show("Güncellenebilir paket bulunamadı.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        });
    }

    private async void InstallVcBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Microsoft Visual C++ paketleri kuruluyor...", async progress =>
        {
            var ok = await RuntimeCheckService.InstallVcRedistAsync(progress);
            await Dispatcher.InvokeAsync(async () =>
            {
                await RefreshRuntimesAsync();
                MessageBox.Show(
                    ok ? "Visual C++ Redistributable kurulumu/güncellemesi tamamlandı." : "winget ile kurulum tamamlanamadı.",
                    "OptiCore",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        });
    }

    private async void UpgradeWingetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WingetGrid.SelectedItem is not WingetUpdateItem item)
        {
            MessageBox.Show("Listeden güncellenecek bir paket seçin.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await _host.RunBusyAsync($"{item.Name} güncelleniyor...", async progress =>
        {
            var res = await RuntimeCheckService.UpgradePackageAsync(item.Id, progress);
            var refreshed = await RuntimeCheckService.CheckWingetUpgradesAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                WingetGrid.ItemsSource = refreshed;
                UpgradeWingetBtn.IsEnabled = refreshed.Count > 0;
                MessageBox.Show(
                    res.ExitCode == 0 ? $"{item.Name} güncellendi." : $"Güncelleme kodu: {res.ExitCode}",
                    "winget",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        });
    }

    private async void RevertEverythingBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("OptiCore ile yapılan tüm değişiklikler geri alınacak. Onaylıyor musunuz?",
            "Tümünü Geri Al", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await _host.RunBusyAsync("Ayarlar geri alınıyor...", async _ =>
        {
            TweakCatalog.RevertAllTweaks();
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshBackups();
                MessageBox.Show("Tüm kayıtlı ayarlar geri alındı.", "OptiCore", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        });
    }

    private async void CreateRestorePointBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Geri yükleme noktası oluşturuluyor...", async _ =>
        {
            var ok = RestorePointService.CreateRestorePoint(out var msg);
            await Dispatcher.InvokeAsync(() =>
                MessageBox.Show(msg, ok ? "Başarılı" : "Uyarı", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning));
        });
    }

    private void OpenSystemRestoreBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "rstrui.exe"),
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Sistem Geri Yükleme açılamadı: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLogFileBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(AppPaths.LogFile))
                AppLogger.Info("Günlük dosyası görüntülendi.");
            Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Günlük dosyası açılamadı: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RefreshBackupsBtn_Click(object sender, RoutedEventArgs e) => RefreshBackups();
}
