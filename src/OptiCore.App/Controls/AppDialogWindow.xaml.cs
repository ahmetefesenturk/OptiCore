using System.Windows;
using OptiCore.App.Infrastructure;

namespace OptiCore.App.Controls;

public partial class AppDialogWindow : Window
{
    public AppDialogWindow(
        string title,
        string message,
        ToastKind kind,
        bool isConfirm,
        bool isDanger,
        string? yesText = null,
        string? noText = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        var accentKey = kind switch
        {
            ToastKind.Success => "SuccessBrush",
            ToastKind.Warning => "WarningBrush",
            ToastKind.Error => "DangerBrush",
            _ => "AccentBrush"
        };
        if (TryFindResource(accentKey) is System.Windows.Media.Brush accentBrush)
            AccentPill.Background = accentBrush;

        if (isConfirm)
        {
            SecondaryBtn.Visibility = Visibility.Visible;
            SecondaryBtn.Content = noText ?? LocalizationManager.Get("Str_No", "Hayır");
            PrimaryBtn.Content = yesText ?? LocalizationManager.Get("Str_Yes", "Evet");
            if (isDanger && TryFindResource("DangerButton") is Style dangerStyle)
                PrimaryBtn.Style = dangerStyle;
        }
        else
        {
            SecondaryBtn.Visibility = Visibility.Collapsed;
            PrimaryBtn.Content = yesText ?? LocalizationManager.Get("Str_Ok", "Tamam");
        }
    }

    private void PrimaryBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void SecondaryBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
