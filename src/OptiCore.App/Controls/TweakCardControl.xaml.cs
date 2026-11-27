using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OptiCore.App.Infrastructure;
using OptiCore.Core.Models;

namespace OptiCore.App.Controls;

public partial class TweakCardControl : UserControl
{
    public ITweak Tweak { get; }
    public bool IsApplied => ToggleSwitch.IsChecked == true;
    private bool _suppressClick;
    public event Action? StateChanged;

    public TweakCardControl(ITweak tweak)
    {
        InitializeComponent();
        Tweak = tweak;

        RebootBadge.Visibility = tweak.RequiresReboot ? Visibility.Visible : Visibility.Collapsed;
        ApplyLocalization();
        LocalizationManager.LanguageChanged += _ => ApplyLocalization();

        switch (tweak.Risk)
        {
            case TweakRisk.Guvenli:
                RiskBadge.Background = new SolidColorBrush(Color.FromRgb(16, 56, 44));
                RiskText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                break;
            case TweakRisk.Orta:
                RiskBadge.Background = new SolidColorBrush(Color.FromRgb(62, 40, 15));
                RiskText.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                break;
            case TweakRisk.Gelismis:
                RiskBadge.Background = new SolidColorBrush(Color.FromRgb(62, 22, 26));
                RiskText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
                break;
        }
    }

    private void ApplyLocalization()
    {
        var (title, desc) = TweakLocalizer.GetLocalizedText(Tweak);
        TitleText.Text = title;
        HelpBubble.Tip = string.IsNullOrWhiteSpace(Tweak.WarningNote)
            ? desc
            : $"{desc}\n\nNot: {Tweak.WarningNote}";
        RiskText.Text = TweakLocalizer.GetRiskLabel(Tweak.Risk);
        RebootText.Text = LocalizationManager.IsEnglish ? "Reboot" : "Yeniden Başlatma";
    }

    public async Task RefreshStateAsync()
    {
        var state = await Task.Run(() => Tweak.GetState());
        ApplyStateToUi(state);
    }

    public void RefreshState()
    {
        ApplyStateToUi(Tweak.GetState());
    }

    private void ApplyStateToUi(TweakState state)
    {
        _suppressClick = true;
        ToggleSwitch.IsChecked = state == TweakState.Applied;
        _suppressClick = false;
        UnknownText.Visibility = state == TweakState.Unknown ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ToggleSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressClick) return;
        var apply = ToggleSwitch.IsChecked == true;

        if (apply && Tweak.Risk == TweakRisk.Gelismis)
        {
            var confirm = DialogService.Confirm(
                "Gelişmiş Ayar Onayı",
                $"{Tweak.Title}\n\n{Tweak.WarningNote ?? Tweak.Description}\n\nBu gelişmiş ayarı uygulamak istiyor musunuz?",
                isDanger: true);
            if (!confirm)
            {
                RefreshState();
                return;
            }
        }

        ToggleSwitch.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                if (apply)
                {
                    Core.Infrastructure.RestorePointService.EnsureSessionRestorePoint(out _);
                    Tweak.Apply();
                }
                else
                {
                    Tweak.Revert();
                }
            });
            RefreshState();
            StateChanged?.Invoke();
            DialogService.Toast(
                apply ? $"Uygulandı: {Tweak.Title}" : $"Geri alındı: {Tweak.Title}",
                ToastKind.Success,
                2600);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("OptiCore", $"Ayar uygulanırken hata oluştu:\n{ex.Message}");
            RefreshState();
        }
        finally
        {
            ToggleSwitch.IsEnabled = true;
        }
    }
}
