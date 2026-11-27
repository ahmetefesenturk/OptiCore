using System;
using System.Linq;
using System.Windows;
using OptiCore.Core.Infrastructure;

namespace OptiCore.App.Infrastructure;

public static class ThemeManager
{
    public static string CurrentTheme { get; private set; } = "Dark";
    public static bool IsDark => !string.Equals(CurrentTheme, "Light", StringComparison.OrdinalIgnoreCase);

    public static event Action<string>? ThemeChanged;

    public static void ApplyTheme(string themeName, bool persist = true)
    {
        var normalized = string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        CurrentTheme = normalized;

        var app = Application.Current;
        if (app != null)
        {
            var merged = app.Resources.MergedDictionaries;
            var existing = merged.FirstOrDefault(d =>
                d.Source != null && d.Source.OriginalString.Contains("Themes/", StringComparison.OrdinalIgnoreCase)
                && (d.Source.OriginalString.Contains("Dark.xaml", StringComparison.OrdinalIgnoreCase)
                    || d.Source.OriginalString.Contains("Light.xaml", StringComparison.OrdinalIgnoreCase)));

            var nextDict = new ResourceDictionary
            {
                Source = new Uri($"Themes/{normalized}.xaml", UriKind.Relative)
            };

            if (existing != null)
            {
                int idx = merged.IndexOf(existing);
                merged[idx] = nextDict;
            }
            else
            {
                merged.Insert(0, nextDict);
            }

            if (app.MainWindow is MainWindow mw)
                mw.ApplyTitleBarTheme(IsDark);
        }

        if (persist)
            SettingsStore.Update(s => s.Theme = normalized);

        ThemeChanged?.Invoke(normalized);
    }
}
