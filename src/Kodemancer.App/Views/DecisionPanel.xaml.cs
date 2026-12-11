using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-10: a stuck task or a task waiting in the files. The note card appears with the S10 appearance and takes the focus; the
/// answer resolves with Confirm and is announced once (premium bar 6). No rule lives here.
/// </summary>
public sealed partial class DecisionPanel : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal DecisionPanel(DecisionPanelViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        EscapeKey.Closes(NoteCard, () => ViewModel.NoteOpen && ViewModel.NoteOnRequest, ViewModel.CancelNoteCommand, this); // M3-16: Esc in the note card is its Cancel (review F-02)
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public DecisionPanelViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DecisionPanelViewModel.NoteOpen) when ViewModel.NoteOpen && ViewModel.NoteOnRequest:
                if (_motion.Animates)
                    Motion.Appear(NoteCard, MotionMoment.NeedsYouAppears, _motion.Reduced);
                // After layout: the card was collapsed until now, so focus set in this tick would not land.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => CardNote.Focus(FocusState.Programmatic));
                break;
            case nameof(DecisionPanelViewModel.Outcome):
                if (ViewModel.Outcome is not null && _motion.Animates)
                    Motion.Appear(OutcomeLine, MotionMoment.NeedsYouResolves, _motion.Reduced);
                _live.Announce(OutcomeText, ViewModel.Outcome ?? string.Empty); // once per real change, after layout
                break;
            case nameof(DecisionPanelViewModel.ProblemText):
                _live.Announce(ProblemLine, ViewModel.ProblemText);
                break;
            case nameof(DecisionPanelViewModel.Opened):
                _live.Announce(OpenedLine, ViewModel.Opened);
                break;
        }
    }
}
