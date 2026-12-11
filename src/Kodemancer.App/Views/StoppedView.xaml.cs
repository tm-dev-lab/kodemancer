using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-24 UI part B: "Stopped, waits for you", bound to the Board host's rows (the words are the view model's).</summary>
public sealed partial class StoppedView : UserControl
{
    private readonly RaiseLimitFlyout _raise;

    internal StoppedView(BoardHostViewModel viewModel, RaiseLimitFlyout raise)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _raise = raise ?? throw new ArgumentNullException(nameof(raise));
        InitializeComponent();
    }

    public BoardHostViewModel ViewModel { get; }

    /// <summary>
    /// A row's one action: "Raise the limit" opens the shared flyout; (M3-10) "See what's stuck" opens the item in Needs you.
    /// "Set up your computer" stays disabled until M3-11's page.
    /// </summary>
    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ParkedRow row } button)
            return;
        if (row.Tone != ParkedTone.Budget)
        {
            ViewModel.SeeStuckCommand.Execute(row);
            return;
        }
        ViewModel.RaiseStoppedCommand.Execute(row);
        _raise.ShowAt(button);
    }
}
