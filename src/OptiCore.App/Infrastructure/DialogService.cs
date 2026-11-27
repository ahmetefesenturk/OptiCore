using System;
using System.Windows;
using OptiCore.App.Controls;

namespace OptiCore.App.Infrastructure;

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error
}

public static class DialogService
{
    public static void Toast(string message, ToastKind kind = ToastKind.Info, int durationMs = 3800)
    {
        var app = Application.Current;
        if (app == null) return;

        app.Dispatcher.InvokeAsync(() =>
        {
            if (app.MainWindow is MainWindow mw)
                mw.ShowToast(message, kind, durationMs);
        });
    }

    public static void ShowInfo(string title, string message)
        => ShowModal(title, message, ToastKind.Info, isConfirm: false, isDanger: false);

    public static void ShowSuccess(string title, string message)
        => ShowModal(title, message, ToastKind.Success, isConfirm: false, isDanger: false);

    public static void ShowWarning(string title, string message)
        => ShowModal(title, message, ToastKind.Warning, isConfirm: false, isDanger: false);

    public static void ShowError(string title, string message)
        => ShowModal(title, message, ToastKind.Error, isConfirm: false, isDanger: false);

    public static bool Confirm(
        string title,
        string message,
        bool isDanger = false,
        string? yesText = null,
        string? noText = null)
        => ShowModal(
            title,
            message,
            isDanger ? ToastKind.Warning : ToastKind.Info,
            isConfirm: true,
            isDanger: isDanger,
            yesText: yesText,
            noText: noText);

    private static bool ShowModal(
        string title,
        string message,
        ToastKind kind,
        bool isConfirm,
        bool isDanger,
        string? yesText = null,
        string? noText = null)
    {
        var app = Application.Current;
        if (app == null) return false;

        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => ShowModal(title, message, kind, isConfirm, isDanger, yesText, noText));

        var owner = app.MainWindow is { IsLoaded: true, IsVisible: true } mw ? mw : null;
        var dlg = new AppDialogWindow(title, message, kind, isConfirm, isDanger, yesText, noText);
        if (owner != null)
            dlg.Owner = owner;
        else
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        return dlg.ShowDialog() == true;
    }
}
