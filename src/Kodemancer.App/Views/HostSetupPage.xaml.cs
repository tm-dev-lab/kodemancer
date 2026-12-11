using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-11: one host-setup step's page. Motion from the catalog: the request card Appears (clip reveal, as a Needs-you panel); as
/// the check passes each command's Done resolves with Confirm, 40 ms apart; a still-failing check brings its output in with
/// Appear. Screenshot runs show settled states only. Live regions are raised once per real change (premium bar 7). No rule
/// lives here.
/// </summary>
public sealed partial class HostSetupPage : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();
    private readonly List<SetupCommandRowView> _rows = [];

    internal HostSetupPage(HostSetupViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        EscapeKey.Closes(NoteCard, () => ViewModel.NoteOpen, ViewModel.CancelNoteCommand, NoteOpener); // M3-16: Esc in the note is its Cancel (review F-02: the note only)
        foreach (var row in ViewModel.Commands)
        {
            var view = new SetupCommandRowView(row);
            _rows.Add(view);
            CommandsHost.Children.Add(view);
        }
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public HostSetupViewModel ViewModel { get; }

    /// <summary>The request card enters (called by the host once the page is in the tree).</summary>
    internal void Arrive()
    {
        if (!_motion.Animates)
            return;
        RequestCard.UpdateLayout(); // the clip reveal needs the card's height
        Motion.Appear(RequestCard, MotionMoment.HostSetupAppears, _motion.Reduced);
    }

    /// <summary>The page's primary: Setup done, or the way back once the step is settled.</summary>
    internal void FocusPrimary()
    {
        if (SetupDoneButton.Visibility == Visibility.Visible)
            SetupDoneButton.Focus(FocusState.Programmatic);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HostSetupViewModel.CheckState) when ViewModel.CheckState == SetupCheckState.Done:
                if (_motion.Animates)
                {
                    for (var i = 0; i < _rows.Count; i++)
                        Motion.Staggered(_rows[i].Done, MotionMoment.HostSetupStepResolves, i, _motion.Reduced);
                }
                break;
            case nameof(HostSetupViewModel.CheckOutput):
                if (ViewModel.CheckOutput.Length > 0 && _motion.Animates)
                    Motion.Appear(OutputBlock, MotionMoment.HostSetupOutputAppears, _motion.Reduced);
                break;
            case nameof(HostSetupViewModel.CheckLine):
                _live.Announce(CheckLineText, ViewModel.CheckLine);
                break;
            case nameof(HostSetupViewModel.Outcome):
                if (ViewModel.Outcome.Length > 0 && _motion.Animates)
                    Motion.Appear(OutcomeLine, MotionMoment.NeedsYouResolves, _motion.Reduced);
                _live.Announce(OutcomeText, ViewModel.Outcome);
                break;
            case nameof(HostSetupViewModel.ProblemText):
                _live.Announce(ProblemLine, ViewModel.ProblemText);
                break;
            case nameof(HostSetupViewModel.Opened):
                _live.Announce(OpenedLine, ViewModel.Opened);
                break;
            case nameof(HostSetupViewModel.NoteOpen) when ViewModel.NoteOpen:
                if (_motion.Animates)
                    Motion.Appear(NoteCard, MotionMoment.NeedsYouAppears, _motion.Reduced);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => NoteBox.Focus(FocusState.Programmatic));
                break;
        }
    }
}
