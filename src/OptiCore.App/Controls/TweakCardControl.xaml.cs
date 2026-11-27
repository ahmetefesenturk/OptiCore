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
        Loaded += (_, _) =>
        {
            LocalizationManager.LanguageChanged -= OnLanguageChanged;
            LocalizationManager.LanguageChanged += OnLanguageChanged;
            ApplyLocalization();
        };
        Unloaded += (_, _) => LocalizationManager.LanguageChanged -= OnLanguageChanged;

        switch (tweak.Risk)
        {
            case TweakRisk.Guvenli:
                RiskBadge.SetResourceReference(Border.BackgroundProperty, "RiskSafeBgBrush");
                RiskText.SetResourceReference(TextBlock.ForegroundProperty, "RiskSafeFgBrush");
                break;
            case TweakRisk.Orta:
                RiskBadge.SetResourceReference(Border.BackgroundProperty, "RiskMediumBgBrush");
                RiskText.SetResourceReference(TextBlock.ForegroundProperty, "RiskMediumFgBrush");
                break;
            case TweakRisk.Gelismis:
                RiskBadge.SetResourceReference(Border.BackgroundProperty, "RiskAdvancedBgBrush");
                RiskText.SetResourceReference(TextBlock.ForegroundProperty, "RiskAdvancedFgBrush");
                break;
        }
    }

    private void OnLanguageChanged(string _) => ApplyLocalization();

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

        var (locTitle, locDesc) = TweakLocalizer.GetLocalizedText(Tweak);
        if (apply && Tweak.Risk == TweakRisk.Gelismis)
        {
            var confirm = DialogService.Confirm(
                LocalizationManager.IsEnglish ? "Advanced Tweak Confirmation" : "Gelişmiş Ayar Onayı",
                LocalizationManager.IsEnglish
                    ? $"{locTitle}\n\n{locDesc}\n\nDo you want to apply this advanced tweak?"
                    : $"{locTitle}\n\n{Tweak.WarningNote ?? locDesc}\n\nBu gelişmiş ayarı uygulamak istiyor musunuz?",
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
                apply
                    ? (LocalizationManager.IsEnglish ? $"Applied: {locTitle}" : $"Uygulandı: {locTitle}")
                    : (LocalizationManager.IsEnglish ? $"Reverted: {locTitle}" : $"Geri alındı: {locTitle}"),
                ToastKind.Success,
                2600);
        }
        catch (Exception ex)
        {
            DialogService.ShowError("OptiCore", LocalizationManager.IsEnglish
                ? $"Error applying tweak:\n{ex.Message}"
                : $"Ayar uygulanırken hata oluştu:\n{ex.Message}");
            RefreshState();
        }
        finally
        {
            ToggleSwitch.IsEnabled = true;
        }
    }
}
