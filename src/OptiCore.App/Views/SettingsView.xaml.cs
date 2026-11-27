using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;
using OptiCore.Core.Tweaks;

namespace OptiCore.App.Views;

public partial class SettingsView : UserControl
{
    private readonly MainWindow _host;
    private string? _latestReleaseUrl;

    public SettingsView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        UpdateAppearanceButtons();
    }

    public void RefreshBackups()
    {
        LogPathText.Text = $"Günlük: {AppPaths.LogFile}";
        UpdateAppearanceButtons();
        _ = RefreshBackupsAsync();
        _ = RefreshRuntimesAsync();
    }

    private void UpdateAppearanceButtons()
    {
        var primary = (Style)FindResource("PrimaryButton");
        var secondary = (Style)FindResource("SecondaryButton");

        ThemeDarkBtn.Style = ThemeManager.IsDark ? primary : secondary;
        ThemeLightBtn.Style = ThemeManager.IsDark ? secondary : primary;

        LangTrBtn.Style = LocalizationManager.IsEnglish ? secondary : primary;
        LangEnBtn.Style = LocalizationManager.IsEnglish ? primary : secondary;
    }

    private void ThemeDarkBtn_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.ApplyTheme("Dark");
        UpdateAppearanceButtons();
        DialogService.Toast("Koyu tema etkinleştirildi.", ToastKind.Info, 2400);
    }

    private void ThemeLightBtn_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.ApplyTheme("Light");
        UpdateAppearanceButtons();
        DialogService.Toast("Açık tema etkinleştirildi.", ToastKind.Info, 2400);
    }

    private void LangTrBtn_Click(object sender, RoutedEventArgs e)
    {
        LocalizationManager.ApplyLanguage("tr");
        UpdateAppearanceButtons();
        DialogService.Toast("Arayüz dili Türkçe olarak ayarlandı.", ToastKind.Info, 2400);
    }

    private void LangEnBtn_Click(object sender, RoutedEventArgs e)
    {
        LocalizationManager.ApplyLanguage("en");
        UpdateAppearanceButtons();
        DialogService.Toast("Language switched to English.", ToastKind.Info, 2400);
    }

    private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatusText.Text = "GitHub Releases kontrol ediliyor...";
        try
        {
            var res = await UpdateCheckerService.CheckForUpdatesAsync();
            UpdateStatusText.Text = res.Message;
            _latestReleaseUrl = res.ReleaseUrl;
            OpenReleaseBtn.Visibility = res.UpdateAvailable && !string.IsNullOrWhiteSpace(res.ReleaseUrl)
                ? Visibility.Visible
                : Visibility.Collapsed;

            DialogService.Toast(
                res.Message,
                res.UpdateAvailable ? ToastKind.Success : (res.Success ? ToastKind.Info : ToastKind.Warning),
                4200);
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void OpenReleaseBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_latestReleaseUrl)
            ? UpdateCheckerService.ReleasesPageUrl
            : _latestReleaseUrl;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Hata", $"Bağlantı açılamadı: {ex.Message}");
        }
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
                DialogService.Toast($"Profil kaydedildi ({exported.AppliedTweakIds.Count} ayar).", ToastKind.Success);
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

        var allowAdv = DialogService.Confirm(
            "Profil İçe Aktar",
            "Profil içindeki Gelişmiş ayarlar da uygulansın mı?");

        await _host.RunBusyAsync("Profil uygulanıyor...", async _ =>
        {
            var res = ProfilePortabilityService.ImportProfile(dlg.FileName, _host.Profile, allowAdv);
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshBackups();
                DialogService.ShowSuccess(
                    "Profil Uygulandı",
                    $"Profil uygulandı.\n• Uygulanan: {res.AppliedCount}\n• Atlanan gelişmiş: {res.SkippedAdvancedCount}\n• Uyumsuz: {res.SkippedInapplicableCount}");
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
                    DialogService.Toast("Güncellenebilir paket bulunamadı.", ToastKind.Info);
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
                DialogService.Toast(
                    ok ? "Visual C++ Redistributable kurulumu/güncellemesi tamamlandı." : "winget ile kurulum tamamlanamadı.",
                    ok ? ToastKind.Success : ToastKind.Warning);
            });
        });
    }

    private async void UpgradeWingetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WingetGrid.SelectedItem is not WingetUpdateItem item)
        {
            DialogService.Toast("Listeden güncellenecek bir paket seçin.", ToastKind.Warning);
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
                DialogService.Toast(
                    res.ExitCode == 0 ? $"{item.Name} güncellendi." : $"Güncelleme kodu: {res.ExitCode}",
                    res.ExitCode == 0 ? ToastKind.Success : ToastKind.Warning);
            });
        });
    }

    private async void RevertEverythingBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!DialogService.Confirm(
            "Tümünü Geri Al",
            "OptiCore ile yapılan tüm değişiklikler geri alınacak. Onaylıyor musunuz?",
            isDanger: true))
            return;

        await _host.RunBusyAsync("Ayarlar geri alınıyor...", async _ =>
        {
            TweakCatalog.RevertAllTweaks();
            _host.ReloadProfile();
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshBackups();
                DialogService.Toast("Tüm kayıtlı ayarlar geri alındı.", ToastKind.Success);
            });
        });
    }

    private async void CreateRestorePointBtn_Click(object sender, RoutedEventArgs e)
    {
        await _host.RunBusyAsync("Geri yükleme noktası oluşturuluyor...", async _ =>
        {
            var ok = RestorePointService.CreateRestorePoint(out var msg);
            await Dispatcher.InvokeAsync(() =>
            {
                if (ok) DialogService.Toast(msg, ToastKind.Success);
                else DialogService.ShowWarning("Geri Yükleme Noktası", msg);
            });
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
            DialogService.ShowError("Hata", $"Sistem Geri Yükleme açılamadı: {ex.Message}");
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
            DialogService.ShowError("Hata", $"Günlük dosyası açılamadı: {ex.Message}");
        }
    }

    private void RefreshBackupsBtn_Click(object sender, RoutedEventArgs e) => RefreshBackups();

    private void CreateShortcutBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = ShortcutHelper.CreatePreGameDesktopShortcut();
            DialogService.Toast($"Masaüstü kısayolu oluşturuldu: {Path.GetFileName(path)}", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Kısayol Oluşturulamadı", ex.Message);
        }
    }
}
