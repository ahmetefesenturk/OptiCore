using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using OptiCore.Core.Models;

namespace OptiCore.App.Controls;

public partial class TweakFilterBar : UserControl
{
    public event Action? FilterChanged;

    private string _activeFilter = "All";

    public TweakFilterBar()
    {
        InitializeComponent();
    }

    public void ApplyFilter(IEnumerable<TweakCardControl> cards)
    {
        var query = SearchBox.Text.Trim();
        int visible = 0;
        int total = 0;

        foreach (var card in cards)
        {
            total++;
            bool matchesQuery = string.IsNullOrEmpty(query)
                || card.Tweak.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || card.Tweak.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                || card.Tweak.Id.Contains(query, StringComparison.OrdinalIgnoreCase);

            bool matchesMode = _activeFilter switch
            {
                "Safe" => card.Tweak.Risk == TweakRisk.Guvenli,
                "Medium" => card.Tweak.Risk == TweakRisk.Orta,
                "Advanced" => card.Tweak.Risk == TweakRisk.Gelismis,
                "Applied" => card.IsApplied,
                _ => true
            };

            bool show = matchesQuery && matchesMode;
            card.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) visible++;
        }

        MatchCountText.Text = $"{visible} / {total}";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        PlaceholderText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        FilterChanged?.Invoke();
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void FilterPill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _activeFilter = tag;
        UpdatePillStyles();
        FilterChanged?.Invoke();
    }

    private void UpdatePillStyles()
    {
        var primary = (Style)FindResource("PrimaryButton");
        var secondary = (Style)FindResource("SecondaryButton");

        FilterAllBtn.Style = _activeFilter == "All" ? primary : secondary;
        FilterSafeBtn.Style = _activeFilter == "Safe" ? primary : secondary;
        FilterMedBtn.Style = _activeFilter == "Medium" ? primary : secondary;
        FilterAdvBtn.Style = _activeFilter == "Advanced" ? primary : secondary;
        FilterAppliedBtn.Style = _activeFilter == "Applied" ? primary : secondary;
    }
}
