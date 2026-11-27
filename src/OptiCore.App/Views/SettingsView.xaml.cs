using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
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
    private List<SuspectChangeItem> _currentSuspects = new();

    private sealed record SymptomOption(TroubleshootSymptom Symptom, string Label)
    {
        public override string ToString() => Label;
    }

    public SettingsView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
        InitSymptomOptions();
        UpdateVersionBanner();
        UpdateAppearanceButtons();
    }

    private void InitSymptomOptions()
    {
        SymptomCombo.ItemsSource = new List<SymptomOption>
        {
            new(TroubleshootSymptom.RecentChanges, "Son Değişiklikler (Tümü - En Yeniden)"),
            new(TroubleshootSymptom.NetworkWifi, "İnternet / Wi-Fi / Ping / Ağ Sorunu"),
            new(TroubleshootSymptom.GpuGamesDisplay, "Oyun FPS / Siyah Ekran / Alt+Tab / Ekran Sorunu"),
            new(TroubleshootSymptom.AudioInputUsb, "Ses / Mikrofon / Fare / Klavye / USB Sorunu"),
            new(TroubleshootSymptom.BootPowerSearch, "Açılış / Güç / Uyku / Arama / Dosya Bulma Sorunu"),
            new(TroubleshootSymptom.AppsUpdatesBrowsers, "Uygulama / Tarayıcı / Windows Update Sorunu")
        };
        SymptomCombo.SelectedIndex = 0;
    }

    private void UpdateVersionBanner()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        var verStr = ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "2.5.0";
        UpdateStatusText.Text = $"OptiCore v{verStr} • İsteğe bağlı sürüm kontrolü (arka planda otomatik istek gönderilmez)";
    }

    public void FocusTroubleshooter()
    {
        RefreshBackups();
        MainScroll.ScrollToTop();
    }

    public void RefreshBackups()
    {
        LogPathText.Text = $"Günlük: {AppPaths.LogFile}";
        UpdateAppearanceButtons();
        RefreshSuspectsForSelectedSymptom();
        RefreshPreGameProcs();
        RefreshLogPreview();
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

    private void SymptomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RefreshSuspectsForSelectedSymptom();

    private void RefreshSuspectsForSelectedSymptom()
    {
        if (SymptomCombo.SelectedItem is not SymptomOption opt) return;
        _currentSuspects = TroubleshooterService.GetSuspectsForSymptom(opt.Symptom);
        SuspectChangesGrid.ItemsSource = _currentSuspects;
        RevertAllSuspectsBtn.IsEnabled = _currentSuspects.Count > 0;
    }

    private async void ScanPcErrorsBtn_Click(object sender, RoutedEventArgs e)
    {
        TroubleshootScanReport? report = null;
        await _host.RunBusyAsync("Son 24 saatlik Windows olay günlükleri taranıyor...", async _ =>
        {
            report = await TroubleshooterService.ScanSystemErrorsAsync(hoursBack: 24);
        });

        if (report == null) return;
        TroubleshootStatusText.Text = report.SummaryText;
        DetectedIssuesGrid.ItemsSource = report.Issues;
        DetectedIssuesGrid.Visibility = report.Issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var matched = report.Issues.SelectMany(i => i.MatchingSuspects)
            .GroupBy(s => s.TweakId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.HappenedBeforeError).First())
            .ToList();

        if (matched.Count > 0)
        {
            _currentSuspects = matched;
            SuspectChangesGrid.ItemsSource = _currentSuspects;
            RevertAllSuspectsBtn.IsEnabled = true;
        }
        else
        {
            RefreshSuspectsForSelectedSymptom();
        }
    }

    private async void RevertSingleSuspectBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tweakId } || string.IsNullOrWhiteSpace(tweakId)) return;
        await _host.RunBusyAsync("Değişiklik geri alınıyor...", _ =>
        {
            TroubleshooterService.RevertChangeById(tweakId);
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        RefreshBackups();
        DialogService.Toast($"Geri alındı: {tweakId}", ToastKind.Success);
    }

    private async void RevertAllSuspectsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSuspects.Count == 0) return;
        if (!DialogService.Confirm(
            "Şüpheli Değişiklikleri Geri Al",
            $"Listelenen {_currentSuspects.Count} değişiklik orijinal haline geri alınacak. Onaylıyor musunuz?",
            isDanger: true))
            return;

        var ids = _currentSuspects.Select(s => s.TweakId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await _host.RunBusyAsync("Şüpheli değişiklikler geri alınıyor...", _ =>
        {
            foreach (var id in ids)
            {
                try { TroubleshooterService.RevertChangeById(id); }
                catch (Exception ex) { AppLogger.Warn($"Şüpheli geri alma uyarısı ({id}): {ex.Message}"); }
            }
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        RefreshBackups();
        DialogService.Toast($"{ids.Count} şüpheli değişiklik geri alındı.", ToastKind.Success);
    }

    private async void UndoLastChangeBtn_Click(object sender, RoutedEventArgs e)
    {
        string? revertedTitle = null;
        await _host.RunBusyAsync("En son değişiklik geri alınıyor...", _ =>
        {
            revertedTitle = TroubleshooterService.RevertLastChange();
            if (revertedTitle != null)
                _host.ReloadProfile();
            return Task.CompletedTask;
        });

        RefreshBackups();
        if (revertedTitle == null)
            DialogService.Toast("Geri alınacak kayıtlı değişiklik bulunamadı.", ToastKind.Info);
        else
            DialogService.Toast($"Son değişiklik geri alındı: {revertedTitle}", ToastKind.Success);
    }

    private async void UndoLastHourBtn_Click(object sender, RoutedEventArgs e)
    {
        var recent = BackupStore.GetRecentTweakIds(TimeSpan.FromHours(1));
        if (recent.Count == 0)
        {
            DialogService.Toast("Son 1 saatte kaydedilmiş değişiklik yok.", ToastKind.Info);
            return;
        }
        if (!DialogService.Confirm(
            "Son 1 Saati Geri Al",
            $"Son 1 saat içinde yapılan {recent.Count} değişiklik geri alınacak. Onaylıyor musunuz?",
            isDanger: true))
            return;

        int count = 0;
        await _host.RunBusyAsync("Son 1 saatlik değişiklikler geri alınıyor...", _ =>
        {
            count = TroubleshooterService.RevertRecentChanges(TimeSpan.FromHours(1));
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        RefreshBackups();
        DialogService.Toast($"Son 1 saatteki {count} değişiklik geri alındı.", ToastKind.Success);
    }

    private async void RevertSelectedBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupSummaryRow row)
        {
            DialogService.Toast("Önce yedek listesinden bir satır seçin.", ToastKind.Warning);
            return;
        }

        if (!DialogService.Confirm(
            "Seçili Yedeği Geri Al",
            $"Hedef: {row.Target}\nOrijinal Değer: {row.OriginalState}\n\nBu değişiklik geri alınsın mı?",
            isDanger: true))
            return;

        await _host.RunBusyAsync("Seçili yedek geri yükleniyor...", _ =>
        {
            if (!string.IsNullOrWhiteSpace(row.TweakId) && row.TweakId is not "gpu-pref" and not "game-compat")
                TroubleshooterService.RevertChangeById(row.TweakId);
            else
                BackupStore.RestoreSingleBackupRow(row);
            _host.ReloadProfile();
            return Task.CompletedTask;
        });
        RefreshBackups();
        DialogService.Toast("Seçili yedek geri alındı.", ToastKind.Success);
    }

    private void ExportBackupsBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "OptiCore Yedek Dosyasını Kaydet",
            Filter = "JSON Yedek (*.json)|*.json",
            FileName = $"OptiCore-Backup-{DateTime.Now:yyyyMMdd}.json"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            BackupStore.ExportBackupJson(dlg.FileName);
            DialogService.Toast("Yedek dosyası dışa aktarıldı.", ToastKind.Success);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("Hata", ex.Message);
        }
    }

    private void RefreshPreGameProcs()
    {
        var list = SettingsStore.Load().PreGameCloseProcessNames;
        PreGameProcsList.ItemsSource = list.ToList();
        PreGameProcEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddPreGameProcBtn_Click(object sender, RoutedEventArgs e)
    {
        var name = PreGameProcInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        SettingsStore.Update(s =>
        {
            if (!s.PreGameCloseProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                s.PreGameCloseProcessNames.Add(name);
        });
        PreGameProcInput.Text = "";
        RefreshPreGameProcs();
        DialogService.Toast($"Oyun öncesi listesine eklendi: {name}", ToastKind.Success, 2200);
    }

    private void RemovePreGameProcBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        SettingsStore.Update(s => s.PreGameCloseProcessNames.RemoveAll(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)));
        RefreshPreGameProcs();
    }

    private void RefreshLogPreview()
    {
        var warnOnly = LogWarnOnlyCheck.IsChecked == true;
        var lines = DiagnosticBundleService.ReadRecentLogLines(150, warnOnly);
        LogPreviewBox.Text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : "(Kayıt bulunamadı)";
        LogPreviewBox.ScrollToEnd();
    }

    private void LogFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RefreshLogPreview();
    }

    private void RefreshLogPreviewBtn_Click(object sender, RoutedEventArgs e) => RefreshLogPreview();

    private async void ExportDiagnosticZipBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Tanılama Paketi Kaydet",
            Filter = "ZIP Arşivi (*.zip)|*.zip",
            FileName = $"OptiCore-Diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };
        if (dlg.ShowDialog() != true) return;

        await _host.RunBusyAsync("Tanılama paketi (.zip) oluşturuluyor...", _ =>
        {
            DiagnosticBundleService.ExportDiagnosticZip(dlg.FileName, _host.Profile);
            return Task.CompletedTask;
        });
        DialogService.Toast("Tanılama paketi kaydedildi.", ToastKind.Success);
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
