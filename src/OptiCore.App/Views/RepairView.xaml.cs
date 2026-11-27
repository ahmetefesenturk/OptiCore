using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OptiCore.Core.Infrastructure;
using OptiCore.Core.Services;

namespace OptiCore.App.Views;

public partial class RepairView : UserControl
{
    private bool _isRunning;

    public RepairView()
    {
        InitializeComponent();
    }

    private sealed class CallbackProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private void AppendLog(string line)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            LogBox.AppendText(line + Environment.NewLine);
            LogBox.ScrollToEnd();
        });
    }

    private async Task RunRepairTaskAsync(string taskTitle, Func<IProgress<string>, Task> action)
    {
        if (_isRunning) return;
        _isRunning = true;
        SetButtonsEnabled(false);

        var progress = new CallbackProgress(AppendLog);

        try
        {
            await action(progress);
            AppLogger.Info($"Onarım görevi tamamlandı: {taskTitle}");
        }
        catch (Exception ex)
        {
            AppendLog($"[HATA] {ex.Message}");
            AppLogger.Error($"Onarım görevi hatası ({taskTitle})", ex);
            MessageBox.Show($"{taskTitle} sırasında hata oluştu:\n{ex.Message}", "Onarım Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRunning = false;
            SetButtonsEnabled(true);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        foreach (var child in ButtonsGrid.Children)
        {
            if (child is Button b) b.IsEnabled = enabled;
        }
    }

    private async void FullRepairBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Tam onarım (SFC -> DISM -> SFC) birkaç dakika sürebilir. Başlatılsın mı?", "Tam Onarım", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await RunRepairTaskAsync("Tam Onarım", p => RepairTools.RunFullRepairAsync(p));
    }

    private async void SfcBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("SFC", p => RepairTools.RunSfcAsync(p));

    private async void DismBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("DISM", p => RepairTools.RunDismAsync(p));

    private async void DiskScanBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("Disk Taraması", p => RepairTools.RunDiskScanAsync(p));

    private async void NetResetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Ağ sıfırlama DNS, Winsock ve IP ayarlarını sıfırlar ve sonrasında yeniden başlatma gerektirir. Devam edilsin mi?", "Ağ Sıfırlama Onayı", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunRepairTaskAsync("Ağ Sıfırlama", p => RepairTools.RunNetworkResetAsync(p));
    }

    private async void WuResetBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("Windows Update Sıfırlama", p => RepairTools.RunWindowsUpdateResetAsync(p));

    private async void IconRebuildBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("Simge Önbelleği", p => RepairTools.RunIconThumbnailRebuildAsync(p));

    private async void StoreResetBtn_Click(object sender, RoutedEventArgs e)
        => await RunRepairTaskAsync("MS Store Sıfırlama", p => RepairTools.RunStoreResetAsync(p));

    private void ClearLogBtn_Click(object sender, RoutedEventArgs e) => LogBox.Clear();
}
