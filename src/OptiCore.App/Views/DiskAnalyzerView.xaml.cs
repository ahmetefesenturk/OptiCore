using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OptiCore.Core.Services;

namespace OptiCore.App.Views;

public partial class DiskAnalyzerView : UserControl
{
    private readonly MainWindow _host;
    private DiskScanResult? _lastResult;
    private DiskNode? _currentNode;
    private bool _topFilesMode;
    private CancellationTokenSource? _scanCts;

    public DiskAnalyzerView(MainWindow host)
    {
        InitializeComponent();
        _host = host;
    }

    public void InitializeView() => _ = RefreshDrivesAsync();

    public void RefreshDrives() => _ = RefreshDrivesAsync();

    private async Task RefreshDrivesAsync()
    {
        var drives = await Task.Run(DiskAnalyzerService.GetAvailableDrives);
        DrivesPanel.ItemsSource = drives;
    }

    private async void ScanAllBtn_Click(object sender, RoutedEventArgs e)
        => await StartScanAsync(null);

    private async void DriveCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string driveRoot } && !string.IsNullOrWhiteSpace(driveRoot))
            await StartScanAsync(driveRoot);
    }

    private void CancelScanBtn_Click(object sender, RoutedEventArgs e)
        => _scanCts?.Cancel();

    private async Task StartScanAsync(string? targetPath)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        SetScanningState(true);
        ScanStatusText.Text = targetPath == null ? "Tüm diskler taranıyor..." : $"{targetPath} taranıyor...";

        var progress = new Progress<DiskScanProgress>(p =>
        {
            ScanStatusText.Text =
                $"Taranıyor: {p.CurrentPath}  •  {p.ScannedFiles:N0} dosya  •  {CleanCategoryItem.FormatBytes(p.ScannedBytes)}";
        });

        try
        {
            var result = targetPath == null
                ? await DiskAnalyzerService.ScanAllDrivesAsync(progress, ct)
                : await DiskAnalyzerService.ScanFolderAsync(targetPath, progress, ct);

            _lastResult = result;
            _currentNode = result.RootNode;
            _topFilesMode = false;
            RenderCurrentView();
            await RefreshDrivesAsync();

            ScanStatusText.Text =
                $"Tarama tamamlandı ({result.Elapsed.TotalSeconds:F1} sn)  •  {result.TotalFiles:N0} dosya, {result.TotalFolders:N0} klasör  •  Toplam: {result.RootNode.SizeDisplay}";
        }
        catch (OperationCanceledException)
        {
            ScanStatusText.Text = "Disk taraması iptal edildi.";
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = $"Tarama hatası: {ex.Message}";
            MessageBox.Show($"Disk taraması sırasında hata oluştu:\n{ex.Message}", "Disk Analizi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetScanningState(false);
        }
    }

    private void SetScanningState(bool scanning)
    {
        ScanAllBtn.IsEnabled = !scanning;
        DrivesPanel.IsEnabled = !scanning;
        CancelScanBtn.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        ScanProgressBar.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderCurrentView()
    {
        var primaryStyle = (Style)FindResource("PrimaryButton");
        var secondaryStyle = (Style)FindResource("SecondaryButton");
        TreeModeBtn.Style = !_topFilesMode ? primaryStyle : secondaryStyle;
        TopFilesModeBtn.Style = _topFilesMode ? primaryStyle : secondaryStyle;

        if (_lastResult == null)
        {
            ItemsGrid.ItemsSource = null;
            UpBtn.IsEnabled = false;
            CurrentPathText.Text = "Henüz tarama yapılmadı";
            return;
        }

        if (_topFilesMode)
        {
            UpBtn.IsEnabled = false;
            CurrentPathText.Text = $"En Büyük Dosyalar (İlk {_lastResult.TopLargestFiles.Count})";
            ItemsGrid.ItemsSource = _lastResult.TopLargestFiles.ToList();
        }
        else if (_currentNode != null)
        {
            UpBtn.IsEnabled = _currentNode.Parent != null;
            CurrentPathText.Text = string.IsNullOrEmpty(_currentNode.FullPath)
                ? $"{_currentNode.Name} ({_currentNode.SizeDisplay})"
                : $"{_currentNode.FullPath} ({_currentNode.SizeDisplay})";
            ItemsGrid.ItemsSource = _currentNode.Children.ToList();
        }

        RecycleSelectedBtn.IsEnabled = false;
    }

    private void UpBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentNode?.Parent == null) return;
        _currentNode = _currentNode.Parent;
        _topFilesMode = false;
        RenderCurrentView();
    }

    private void TreeModeBtn_Click(object sender, RoutedEventArgs e)
    {
        _topFilesMode = false;
        RenderCurrentView();
    }

    private void TopFilesModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult == null) return;
        _topFilesMode = true;
        RenderCurrentView();
    }

    private void ItemsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RecycleSelectedBtn.IsEnabled = ItemsGrid.SelectedItem is DiskNode node && !string.IsNullOrWhiteSpace(node.FullPath);
    }

    private void ItemsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsGrid.SelectedItem is DiskNode { IsDirectory: true } node)
        {
            _currentNode = node;
            _topFilesMode = false;
            RenderCurrentView();
        }
    }

    private void ItemsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? dep = e.OriginalSource as DependencyObject;
        while (dep != null && dep is not DataGridRow)
            dep = VisualTreeHelper.GetParent(dep);

        if (dep is DataGridRow row)
        {
            row.IsSelected = true;
            ItemsGrid.SelectedItem = row.Item;
        }
    }

    private void RowContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var node = ItemsGrid.SelectedItem as DiskNode;
        bool hasPath = node != null && !string.IsNullOrWhiteSpace(node.FullPath);
        CtxOpenFolderItem.IsEnabled = node is { IsDirectory: true };
        CtxRescanItem.IsEnabled = node is { IsDirectory: true } && hasPath;
        CtxRecycleItem.IsEnabled = hasPath;
    }

    private void CtxOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is DiskNode { IsDirectory: true } node)
        {
            _currentNode = node;
            _topFilesMode = false;
            RenderCurrentView();
        }
    }

    private void CtxOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is not DiskNode node || string.IsNullOrWhiteSpace(node.FullPath))
            return;

        try
        {
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorer = Path.Combine(winDir, "explorer.exe");
            var args = node.FullPath.Length <= 3
                ? $"\"{node.FullPath}\""
                : $"/select,\"{node.FullPath}\"";

            Process.Start(new ProcessStartInfo
            {
                FileName = explorer,
                Arguments = args,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Konum açılamadı: {ex.Message}", "Disk Analizi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CtxCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is DiskNode node && !string.IsNullOrWhiteSpace(node.FullPath))
            Clipboard.SetText(node.FullPath);
    }

    private async void CtxRescan_Click(object sender, RoutedEventArgs e)
    {
        if (ItemsGrid.SelectedItem is DiskNode { IsDirectory: true } node && !string.IsNullOrWhiteSpace(node.FullPath))
            await StartScanAsync(node.FullPath);
    }

    private async void CtxRecycle_Click(object sender, RoutedEventArgs e)
        => await RecycleSelectedNodeAsync();

    private async void RecycleSelectedBtn_Click(object sender, RoutedEventArgs e)
        => await RecycleSelectedNodeAsync();

    private async Task RecycleSelectedNodeAsync()
    {
        if (ItemsGrid.SelectedItem is not DiskNode node || string.IsNullOrWhiteSpace(node.FullPath))
            return;

        if (node.IsProtected)
        {
            MessageBox.Show(
                $"'{node.FullPath}' korunan bir Windows sistem veya kullanıcı kök klasörüdür; güvenliğiniz için silinemez.",
                "Korunan Sistem Öğesi",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var kind = node.IsDirectory ? "klasör (ve içindekiler)" : "dosya";
        if (MessageBox.Show(
            $"Bu {kind} Geri Dönüşüm Kutusuna taşınacak:\n\n{node.FullPath}\nBoyut: {node.SizeDisplay}\n\nDevam edilsin mi?",
            "Geri Dönüşüm Kutusuna Gönder",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await _host.RunBusyAsync("Geri Dönüşüm Kutusuna taşınıyor...", _ =>
        {
            DiskAnalyzerService.SendToRecycleBin(node.FullPath);
            return Task.CompletedTask;
        });

        DiskAnalyzerService.RemoveNodeFromTree(node);
        _lastResult?.TopLargestFiles.RemoveAll(f =>
            string.Equals(f.FullPath, node.FullPath, StringComparison.OrdinalIgnoreCase)
            || (node.IsDirectory && f.FullPath.StartsWith(node.FullPath + @"\", StringComparison.OrdinalIgnoreCase)));

        RenderCurrentView();
        await RefreshDrivesAsync();
    }
}
