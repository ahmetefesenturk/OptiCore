using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;

namespace OptiCore.App;

public partial class App : Application
{
    public static NetworkMonitor SharedNetworkMonitor { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a.Equals("--prep-game", StringComparison.OrdinalIgnoreCase)))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                AppLogger.Info("Headless oyun öncesi hazırlık (--prep-game) başlatıldı.");
                GameBoostService.PrepareForGaming();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Headless --prep-game hatası", ex);
            }
            Shutdown(0);
            return;
        }

        var s = SettingsStore.Load();
        ThemeManager.ApplyTheme(s.Theme, persist: false);
        LocalizationManager.ApplyLanguage(s.Language, persist: false);

        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        AppLogger.Info("OptiCore başlatıldı.");

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            ThermalMonitorService.Shutdown();
            SharedNetworkMonitor.Dispose();
        }
        catch { }
        AppLogger.Info("OptiCore kapatıldı.");
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLogger.Error("Beklenmeyen arayüz hatası", e.Exception);
        DialogService.ShowError("OptiCore - Hata", $"Beklenmeyen bir hata oluştu:\n\n{e.Exception.Message}");
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            AppLogger.Error("Beklenmeyen sistem hatası", ex);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("Arka plan görev hatası", e.Exception);
        e.SetObserved();
    }
}
