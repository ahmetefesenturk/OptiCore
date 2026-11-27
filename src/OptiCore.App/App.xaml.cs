using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;

namespace OptiCore.App;

public partial class App : Application
{
    public static NetworkMonitor SharedNetworkMonitor { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        AppLogger.Info("OptiCore başlatıldı.");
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
        MessageBox.Show(
            $"Beklenmeyen bir hata oluştu:\n\n{e.Exception.Message}",
            "OptiCore - Hata",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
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
