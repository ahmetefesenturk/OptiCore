using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using OptiCore.App.Infrastructure;
using OptiCore.App.Views;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Models;
using OptiCore.Core.Services;

namespace OptiCore.App;

public partial class MainWindow : Window
{
    public SystemProfile Profile { get; private set; } = new();

    private readonly OverviewView _overviewView;
    private readonly PcTweaksView _pcTweaksView;
    private readonly NetworkView _networkView;
    private readonly GpuGamesView _gpuGamesView;
    private readonly CleanupView _cleanupView;
    private readonly DiskAnalyzerView _diskAnalyzerView;
    private readonly RepairView _repairView;
    private readonly SettingsView _settingsView;

    private bool _pcBuilt;
    private bool _netBuilt;
    private bool _gpuBuilt;
    private bool _cleanupBuilt;
    private bool _diskBuilt;

    private readonly DispatcherTimer _tickTimer;
    private readonly TrayIconHelper _trayIcon;
    private PerformanceCounter? _cpuCounter;
    private int _tickCounter;
    private double? _lastGpuPct;
    private double? _lastPingMs;
    private ThermalSnapshot? _lastThermal;
    private DateTime _lastAutoRamUtc = DateTime.MinValue;
    private bool _samplingSlowMetrics;
    private bool _tickRunning;
    private bool _forceExit;
    private CancellationTokenSource? _ocCts;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        CheckAdminBanner();

        _overviewView = new OverviewView(this);
        _pcTweaksView = new PcTweaksView(this);
        _networkView = new NetworkView(this);
        _gpuGamesView = new GpuGamesView(this);
        _cleanupView = new CleanupView(this);
        _diskAnalyzerView = new DiskAnalyzerView(this);
        _repairView = new RepairView();
        _settingsView = new SettingsView(this);

        PageHost.Content = _overviewView;

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += TickTimer_Tick;

        _trayIcon = new TrayIconHelper(
            this,
            onOpen: () => _trayIcon!.RestoreWindow(),
            onCleanRam: () => _ = Task.Run(() => MemoryCleaner.Clean(standbyOnly: true)),
            onToggleGameSession: async () =>
            {
                await ToggleGameSessionAsync();
                _overviewView.UpdateGameSessionButton();
            },
            onExit: () =>
            {
                _forceExit = true;
                Close();
            });

        SourceInitialized += (_, _) =>
        {
            ApplyDarkTitleBar();
            _trayIcon.Initialize();
        };
        Loaded += MainWindow_Loaded;
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
        }
        catch { }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var profileTask = Task.Run(() => SystemProfiler.Collect());
        var counterTask = Task.Run(() =>
        {
            try
            {
                var c = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                c.NextValue();
                return c;
            }
            catch { return null; }
        });

        Profile = await profileTask;
        _cpuCounter = await counterTask;

        _overviewView.BindProfile(Profile);
        _tickTimer.Start();
        await _overviewView.RefreshChecklistAsync(force: true);
    }

    public async Task<OneClickSummary?> RunOneClickWithProgressAsync()
    {
        _ocCts?.Dispose();
        _ocCts = new CancellationTokenSource();

        OcSectionText.Text = "Şu an bakılıyor: Güvenlik";
        OcActionText.Text = "Hazırlanıyor...";
        OcPercentText.Text = "%0";
        OcStepCountText.Text = "0 / 0";
        OcProgressBar.Value = 0;
        OcBenefitText.Text = "Sisteminiz için güvenli ve stabil optimizasyon adımları başlatılıyor.";
        OcStatsText.Text = "Uygulanan: 0  •  Zaten hazır: 0";
        OcCancelBtn.IsEnabled = true;
        OneClickOverlay.Visibility = Visibility.Visible;

        var progress = new Progress<OneClickProgress>(p =>
        {
            OcSectionText.Text = p.Percent >= 100 ? "Durum: Tamamlandı" : $"Şu an bakılıyor: {p.SectionTitle}";
            OcActionText.Text = p.ActionTitle;
            OcPercentText.Text = $"%{p.Percent}";
            OcStepCountText.Text = $"{p.CurrentStep} / {p.TotalSteps}";
            OcProgressBar.Value = p.Percent;
            OcBenefitText.Text = p.BenefitText;
            OcStatsText.Text = $"Uygulanan: {p.AppliedSoFar}  •  Zaten hazır: {p.AlreadyOkSoFar}";
            if (p.Percent >= 100)
                OcCancelBtn.IsEnabled = false;
        });

        try
        {
            var summary = await OneClickOptimizer.RunAsync(Profile, progress, _ocCts.Token);
            if (!summary.Cancelled)
            {
                await Task.Delay(850);
            }

            Profile = await Task.Run(() => SystemProfiler.Collect());
            _overviewView.BindProfile(Profile);
            return summary;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Tek tıkla optimizasyon hatası", ex);
            MessageBox.Show($"Optimizasyon sırasında hata oluştu:\n\n{ex.Message}", "OptiCore - Hata", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
        finally
        {
            OneClickOverlay.Visibility = Visibility.Collapsed;
            _ocCts?.Dispose();
            _ocCts = null;
        }
    }

    private void OcCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        OcCancelBtn.IsEnabled = false;
        OcActionText.Text = "Mevcut adımdan sonra iptal ediliyor...";
        _ocCts?.Cancel();
    }

    public async Task ToggleGameSessionAsync()
    {
        if (GameBoostService.IsSessionActive)
        {
            await RunBusyAsync("Oyun oturumu sonlandırılıyor...", async _ =>
            {
                GameBoostService.EndSession();
                await Dispatcher.InvokeAsync(() =>
                    MessageBox.Show("Oyun oturumu bitirildi. Arka plan indirme ve zamanlayıcı ayarları normale döndürüldü.",
                        "OptiCore Oyun Oturumu", MessageBoxButton.OK, MessageBoxImage.Information));
            });
        }
        else
        {
            await RunBusyAsync("Oyun oturumu başlatılıyor...", async _ =>
            {
                App.SharedNetworkMonitor.Stop();
                var games = SettingsStore.Load().MyGameExes;
                var res = GameBoostService.StartSession(games);
                await Dispatcher.InvokeAsync(() =>
                    MessageBox.Show(
                        $"Oyun Oturumu Aktif (Anti-Cheat Güvenli Mod)!\n• 0.5 ms yüksek hassasiyetli zamanlayıcı açıldı\n• Standby RAM temizlendi: {res.Memory.FreedMb:F0} MB açıldı\n• Arka plan Windows indirmeleri durduruldu\n• Çekirdek ağ izleyicisi (ETW) kapatıldı\n• Oyun işlemlerine müdahale edilmedi (Vanguard/EAC/BattlEye güvenli)\n• Algılanan kayıtlı oyun: {(res.DetectedGamesCount > 0 ? string.Join(", ", res.DetectedNames) : "Çalışan kayıtlı oyun yok")}",
                        "OptiCore Oyun Oturumu",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information));
            });
        }
    }

    private void MinimizeToTrayBtn_Click(object sender, RoutedEventArgs e)
    {
        _ = Task.Run(() => App.SharedNetworkMonitor.Stop());
        Hide();
    }

    private void CheckAdminBanner()
    {
        using var id = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(id);
        var isAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator);
        AdminBadgeText.Text = isAdmin ? "Yönetici • v2.1" : "Sınırlı Yetki • v2.1";
    }

    public void ReloadProfile()
    {
        Profile = SystemProfiler.Collect();
        Dispatcher.Invoke(() => _overviewView.BindProfile(Profile));
    }

    public void NavigateTo(string key)
    {
        switch (key)
        {
            case "Overview": NavOverview.IsChecked = true; break;
            case "Pc": NavPc.IsChecked = true; break;
            case "Network": NavNetwork.IsChecked = true; break;
            case "Gpu": NavGpu.IsChecked = true; break;
            case "Cleanup": NavCleanup.IsChecked = true; break;
            case "Disk": NavDisk.IsChecked = true; break;
            case "Repair": NavRepair.IsChecked = true; break;
            case "Settings": NavSettings.IsChecked = true; break;
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHost == null || sender is not RadioButton { Tag: string tag }) return;

        if (tag == "Network" && !GameBoostService.IsSessionActive)
            _ = Task.Run(() => App.SharedNetworkMonitor.Start());
        else
            _ = Task.Run(() => App.SharedNetworkMonitor.Stop());

        switch (tag)
        {
            case "Overview":
                PageHost.Content = _overviewView;
                if (!string.IsNullOrEmpty(Profile.CpuName) && Profile.CpuName != "Bilinmiyor")
                    _ = _overviewView.RefreshChecklistAsync(force: false);
                break;

            case "Pc":
                PageHost.Content = _pcTweaksView;
                if (!_pcBuilt)
                {
                    _pcBuilt = true;
                    _pcTweaksView.BuildCards();
                }
                _ = _pcTweaksView.RefreshStatesAsync();
                break;

            case "Network":
                PageHost.Content = _networkView;
                if (!_netBuilt)
                {
                    _netBuilt = true;
                    _networkView.InitializeView();
                }
                else
                {
                    _ = _networkView.RefreshStatesAsync();
                }
                break;

            case "Gpu":
                PageHost.Content = _gpuGamesView;
                if (!_gpuBuilt)
                {
                    _gpuBuilt = true;
                    _gpuGamesView.InitializeView();
                }
                else
                {
                    _ = _gpuGamesView.RefreshGpuProcessesAsync();
                }
                break;

            case "Cleanup":
                PageHost.Content = _cleanupView;
                if (!_cleanupBuilt)
                {
                    _cleanupBuilt = true;
                    _cleanupView.InitializeView();
                }
                else
                {
                    _cleanupView.RefreshRamLabel();
                }
                break;

            case "Disk":
                PageHost.Content = _diskAnalyzerView;
                if (!_diskBuilt)
                {
                    _diskBuilt = true;
                    _diskAnalyzerView.InitializeView();
                }
                else
                {
                    _diskAnalyzerView.RefreshDrives();
                }
                break;

            case "Repair":
                PageHost.Content = _repairView;
                break;

            case "Settings":
                PageHost.Content = _settingsView;
                _settingsView.RefreshBackups();
                break;
        }
    }

    private async void TickTimer_Tick(object? sender, EventArgs e)
    {
        if (_tickRunning) return;
        _tickRunning = true;
        try
        {
            _tickCounter++;

            double cpuPct = 0;
            try { cpuPct = _cpuCounter?.NextValue() ?? 0; } catch { }
            var mem = MemoryCleaner.GetMemoryStatus();

            var settings = SettingsStore.Load();

            if (mem.AvailablePercent > 0 && mem.AvailablePercent < 20.0
                && settings.AutoRamCleanEnabled
                && (DateTime.UtcNow - _lastAutoRamUtc).TotalMinutes >= 3)
            {
                _lastAutoRamUtc = DateTime.UtcNow;
                _ = Task.Run(() => MemoryCleaner.Clean(standbyOnly: true));
            }

            if (_tickCounter % 3 == 0 && settings.AutoGameBoostEnabled && settings.MyGameExes.Count > 0)
            {
                var gameExes = settings.MyGameExes;
                _ = Task.Run(() => GameBoostService.AutoBoostCheck(gameExes));
            }

            if (!IsVisible) return;

            if (ReferenceEquals(PageHost.Content, _networkView))
            {
                var netList = await Task.Run(() => App.SharedNetworkMonitor.SampleSecond());
                _networkView.UpdateLiveProcesses(netList);
            }

            if (ReferenceEquals(PageHost.Content, _overviewView))
            {
                if (!_samplingSlowMetrics && (_tickCounter == 1 || _tickCounter % 4 == 0))
                {
                    _samplingSlowMetrics = true;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using var ping = new Ping();
                            var reply = await ping.SendPingAsync("1.1.1.1", 1000);
                            _lastPingMs = reply.Status == IPStatus.Success ? reply.RoundtripTime : -1;
                        }
                        catch { _lastPingMs = -1; }

                        try
                        {
                            var gpu = await GpuMonitor.SampleAsync();
                            if (gpu.Supported) _lastGpuPct = gpu.TotalGpuPercent;
                        }
                        catch { }

                        try
                        {
                            _lastThermal = ThermalMonitorService.Sample();
                        }
                        catch { }
                        finally { _samplingSlowMetrics = false; }
                    });
                }
                _overviewView.UpdateLiveMetrics(cpuPct, mem, _lastGpuPct, _lastPingMs, _lastThermal);
            }
            else if (ReferenceEquals(PageHost.Content, _cleanupView) && _cleanupBuilt)
            {
                _cleanupView.RefreshRamLabel();
            }
        }
        finally
        {
            _tickRunning = false;
        }
    }

    public async Task RunBusyAsync(string initialMessage, Func<IProgress<string>, Task> work)
    {
        BusyMessageText.Text = initialMessage;
        BusyOverlay.Visibility = Visibility.Visible;

        var progress = new Progress<string>(msg => BusyMessageText.Text = msg);
        try
        {
            await Task.Run(() => work(progress));
        }
        catch (Exception ex)
        {
            AppLogger.Error($"İşlem hatası ({initialMessage})", ex);
            MessageBox.Show($"İşlem sırasında bir hata oluştu:\n\n{ex.Message}", "OptiCore - Hata", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BusyOverlay.Visibility = Visibility.Collapsed;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_forceExit && SettingsStore.Load().MinimizeToTrayEnabled)
        {
            e.Cancel = true;
            _ = Task.Run(() => App.SharedNetworkMonitor.Stop());
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _tickTimer.Stop();
        _cpuCounter?.Dispose();
        _trayIcon.Dispose();
        if (GameBoostService.IsSessionActive)
        {
            try { GameBoostService.EndSession(); } catch { }
        }
        TimerResolutionService.DisableHighPrecision();
        base.OnClosed(e);
    }
}
