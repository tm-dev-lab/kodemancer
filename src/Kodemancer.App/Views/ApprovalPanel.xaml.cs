using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-10: a command or a protected file waiting for the human. The outcome resolves with Confirm (premium bar 6) and is
/// announced once, politely, when the broker answered; focus starts on Allow so Enter allows and Tab reaches the rest.
/// </summary>
public sealed partial class ApprovalPanel : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal ApprovalPanel(ApprovalPanelViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public ApprovalPanelViewModel ViewModel { get; }

    /// <summary>The panel's primary, for the page's keyboard path.</summary>
    internal Control Primary => AllowButton;

    /// <summary>The outcome (polite) and a failed answer (assertive) are announced once per real change, after layout.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ApprovalPanelViewModel.Outcome):
                if (ViewModel.Outcome is not null && _motion.Animates)
                    Motion.Appear(OutcomeLine, MotionMoment.NeedsYouResolves, _motion.Reduced);
                _live.Announce(OutcomeText, ViewModel.Outcome ?? string.Empty);
                break;
            case nameof(ApprovalPanelViewModel.ProblemText):
                _live.Announce(ProblemLine, ViewModel.ProblemText);
                break;
        }
    }

    /// <summary>A choice in More choices: the command runs (its Command binding); the flyout closes.</summary>
    private void OnMoreChosen(object sender, RoutedEventArgs e) => MoreFlyout.Hide();

    /// <summary>M3-16 review F-01: the access key does nothing while a dialog is open (<see cref="AccessKeyGate"/>).</summary>
    private void OnAccessKeyInvoked(UIElement sender, Microsoft.UI.Xaml.Input.AccessKeyInvokedEventArgs args) => AccessKeyGate.OnInvoked(this, args); // "this": an instance handler, as XAML needs
}
