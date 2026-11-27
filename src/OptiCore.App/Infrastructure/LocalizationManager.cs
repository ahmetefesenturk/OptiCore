using System;
using System.Linq;
using System.Windows;
using OptiCore.Core.Infrastructure;

namespace OptiCore.App.Infrastructure;

public static class LocalizationManager
{
    public static string CurrentLanguage { get; private set; } = "tr";
    public static bool IsEnglish => string.Equals(CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);

    public static event Action<string>? LanguageChanged;

    public static void ApplyLanguage(string lang, bool persist = true)
    {
        var normalized = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "tr";
        CurrentLanguage = normalized;
        CoreLocalization.IsEnglish = IsEnglish;

        var app = Application.Current;
        if (app != null)
        {
            var merged = app.Resources.MergedDictionaries;
            var existing = merged.FirstOrDefault(d =>
                d.Source != null && d.Source.OriginalString.Contains("Resources/Strings.", StringComparison.OrdinalIgnoreCase));

            var nextDict = new ResourceDictionary
            {
                Source = new Uri($"Resources/Strings.{normalized}.xaml", UriKind.Relative)
            };

            if (existing != null)
            {
                int idx = merged.IndexOf(existing);
                merged[idx] = nextDict;
            }
            else
            {
                merged.Add(nextDict);
            }
        }

        if (persist)
            SettingsStore.Update(s => s.Language = normalized);

        LanguageChanged?.Invoke(normalized);
    }

    public static string Get(string key, string fallback = "")
    {
        var app = Application.Current;
        if (app != null && app.TryFindResource(key) is string value)
            return value;
        return fallback;
    }
}
