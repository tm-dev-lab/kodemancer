using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-22d (gap4/DecidedAlone): the flyout's content; the card fills it when the flyout opens.</summary>
public sealed partial class DecidedAloneFlyout : UserControl
{
    public DecidedAloneFlyout()
    {
        InitializeComponent();
    }

    /// <summary>Closes the flyout (the × button); Esc and a click outside close it on their own.</summary>
    internal Action? Close { get; set; }

    /// <summary>Shows the card's task and rows.</summary>
    internal void Show(CardDisplay display)
    {
        ArgumentNullException.ThrowIfNull(display);
        TaskLine.Text = display.DecisionsTask;
        Rows.ItemsSource = display.Decisions;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close?.Invoke();
}
