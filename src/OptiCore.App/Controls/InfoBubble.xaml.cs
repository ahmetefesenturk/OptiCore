using System.Windows;
using System.Windows.Controls;

namespace OptiCore.App.Controls;

public partial class InfoBubble : UserControl
{
    public static readonly DependencyProperty TipProperty =
        DependencyProperty.Register(
            nameof(Tip),
            typeof(string),
            typeof(InfoBubble),
            new PropertyMetadata(string.Empty));

    public string Tip
    {
        get => (string)GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    public InfoBubble()
    {
        InitializeComponent();
    }
}
