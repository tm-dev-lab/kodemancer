using Kodemancer.Presentation.Finish;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>One numbered step under "Plan the fix opens a conversation …".</summary>
public sealed record HoldStep(string Number, string Text);

/// <summary>M3-33: the held panel's words (<see cref="HoldPanel"/>); the host adds the buttons. No rule lives here.</summary>
public sealed partial class HoldPanelView : UserControl
{
    public static readonly DependencyProperty HoldProperty =
        DependencyProperty.Register(nameof(Hold), typeof(HoldPanel), typeof(HoldPanelView), new PropertyMetadata(null));

    public HoldPanelView()
    {
        InitializeComponent();
    }

    public HoldPanel? Hold
    {
        get => (HoldPanel?)GetValue(HoldProperty);
        set => SetValue(HoldProperty, value);
    }

    /// <summary>The heading and why (off in Needs you, whose panel has its own heading and body).</summary>
    public Visibility ShowsHeader { get; set; } = Visibility.Visible;
}
