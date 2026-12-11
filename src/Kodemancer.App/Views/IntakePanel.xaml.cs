using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-23: the Board's project-intake panel. Motion from the catalog: the card that takes the panel's place Appears (the
/// progress inset replacing the offer, an edge panel, the end). The step under way is a polite live region raised once per
/// step, and the end's title once per end (premium bar 7). Show details opens in place. No rule lives here.
/// </summary>
public sealed partial class IntakePanel : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal IntakePanel(IntakeViewModel viewModel, MotionGate motion)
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

    public IntakeViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(IntakeViewModel.Mode):
                Arrive();
                if (ViewModel.IsEnded)
                    _live.Announce(EndTitleText, ViewModel.EndTitle);
                else
                    _live.Announce(EndTitleText, string.Empty);
                break;
            case nameof(IntakeViewModel.Steps):
                var now = ViewModel.Steps.FirstOrDefault(s => s.IsNow)?.Text ?? string.Empty;
                StepNow.Text = now;
                _live.Announce(StepNow, now);
                break;
        }
    }

    /// <summary>The card now on screen enters (screenshot runs show settled states only).</summary>
    private void Arrive()
    {
        if (!_motion.Animates)
            return;
        var card = ViewModel.Mode switch
        {
            IntakeMode.Offer => OfferCard,
            IntakeMode.Large => LargeCard,
            IntakeMode.Git => GitCard,
            IntakeMode.Running => RunCard,
            IntakeMode.Ended => EndCard,
            IntakeMode.Review => ReviewCard,
            IntakeMode.Rebuilt => RebuiltCard,
            _ => null,
        };
        if (card is not null)
            Motion.Appear(card, MotionMoment.EmptyOrErrorState, _motion.Reduced);
    }

    /// <summary>The panel's one primary, for the Board's initial focus.</summary>
    internal bool FocusPrimary()
    {
        Control? primary = ViewModel.Mode switch
        {
            IntakeMode.Offer => ViewModel.NeedsService ? ConnectButton : AnalyzeButton,
            IntakeMode.Large => AnalyzePartButton,
            IntakeMode.Git => CheckAgainButton,
            IntakeMode.Running => StopButton,
            IntakeMode.Ended => AnalyzeAgainButton,
            IntakeMode.Review => OpenSummaryButton,
            IntakeMode.Rebuilt => OpenBoardButton,
            _ => null,
        };
        return primary?.Focus(FocusState.Programmatic) == true;
    }

    private void OnPartChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { DataContext: IntakePartRow row })
            ViewModel.ChoosePart(row);
    }

    private void OnOfferDetails(object sender, RoutedEventArgs e) => Toggle(OfferDetails, OfferChevron);

    private void OnGitDetails(object sender, RoutedEventArgs e) => Toggle(GitDetails, GitChevron);

    private void OnEndDetails(object sender, RoutedEventArgs e) => Toggle(EndDetails, EndChevron);

    private void OnRebuiltDetails(object sender, RoutedEventArgs e) => Toggle(RebuiltDetails, RebuiltChevron);

    /// <summary>Show details opens in place (closed by default, principle 10); the chevron turns with it.</summary>
    private void Toggle(FrameworkElement details, FontIcon chevron)
    {
        var open = details.Visibility != Visibility.Visible;
        details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        chevron.Glyph = IntakeUi.Chevron(open);
        if (open && _motion.Animates)
            Motion.Appear(details, MotionMoment.EmptyOrErrorState, _motion.Reduced);
    }
}
