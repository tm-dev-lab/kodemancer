using System.ComponentModel;
using System.Runtime.InteropServices;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-12: the Review page. Hosts the diff and the Proof panel, plays the page's motion from <see cref="MotionCatalog"/>
/// (details and answers appear, the tries resolve with Confirm's stagger, the Proof moment, the card arriving from the
/// Board), puts focus on the page's primary action and raises the page's live regions once per real change
/// (<see cref="LiveAnnouncer"/>: the answer, Open in editor's note, Copied, and the error state when it appears). No rule lives here.
/// </summary>
public sealed partial class ReviewView : UserControl
{
    /// <summary>The connected animation's key: the Board card prepares it, the Review header starts it.</summary>
    internal const string CardAnimation = "km-review-card";

    private readonly MotionGate _motion;
    private readonly ProofPanel _proof;
    private readonly LiveAnnouncer _live = new();
    private bool _arriving;

    internal ReviewView(ReviewViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        DiffSlot.Content = new DiffView(viewModel, motion);
        _proof = new ProofPanel(viewModel, motion);
        ProofSlot.Content = _proof;
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ProofMoment += () => _proof.PlayProofMoment();
    }

    public ReviewViewModel ViewModel { get; }

    /// <summary>The Board card the person opened travels to the header once the task is drawn (skipped in screenshots and reduced motion).</summary>
    internal void ArriveFromCard()
    {
        _arriving = true;
        if (ViewModel.State == ReviewState.Content)
            StartArrival();
    }

    internal void FocusPrimary()
    {
        Control? target = ViewModel.State switch
        {
            ReviewState.Empty => OpenBoardButton,
            ReviewState.Failed => RetryButton,
            ReviewState.Content when ViewModel.NoteOpen => NoteInput,
            ReviewState.Content when ViewModel.AcceptCommand.CanExecute(null) && !ViewModel.Answered => AcceptButton,
            ReviewState.Content => ChangesButton,
            _ => null,
        };
        target?.Focus(FocusState.Programmatic);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReviewViewModel.State):
                if (ViewModel.State == ReviewState.Content && _arriving)
                    StartArrival();
                else if (ViewModel.State is ReviewState.Empty or ReviewState.Failed)
                    Play(this, MotionMoment.EmptyOrErrorState);
                if (ViewModel.State != ReviewState.Loading)
                    FocusLater();
                _live.Announce(TaskNotShownTitle, ViewModel.State == ReviewState.Failed ? ReviewText.TaskNotShown : string.Empty);
                break;
            case nameof(ReviewViewModel.EditorNote):
                _live.Announce(EditorNoteText, ViewModel.EditorNote);
                break;
            case nameof(ReviewViewModel.CopyNote):
                _live.Announce(CopyNoteText, ViewModel.CopyNote);
                break;
            case nameof(ReviewViewModel.VerdictDetailsOpen) when ViewModel.VerdictDetailsOpen:
                Play(VerdictDetails, MotionMoment.ReviewAppear);
                break;
            case nameof(ReviewViewModel.ChangesOpen) when ViewModel.ChangesOpen:
                Play(DiffSlot, MotionMoment.ReviewAppear);
                break;
            case nameof(ReviewViewModel.NoteOpen):
                if (ViewModel.NoteOpen)
                    Play(NoteBox, MotionMoment.ReviewAppear);
                FocusLater();
                break;
            case nameof(ReviewViewModel.AnswerText):
                if (ViewModel.AnswerText.Length > 0)
                    Play(AnswerArea, MotionMoment.ReviewAppear);
                _live.Announce(AnswerLine, ViewModel.AnswerText);
                break;
        }
    }

    /// <summary>The tries resolve with Confirm's stagger (muted to their result, 40 ms apart) as the details open.</summary>
    private void OnAttemptPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_motion.Animates && ViewModel.VerdictDetailsOpen)
            Motion.Staggered(args.Element, MotionMoment.AttemptResolves, args.Index, _motion.Reduced);
    }

    private void StartArrival()
    {
        _arriving = false;
        // After layout: the header has just been made visible and has no size yet in this call.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                var animation = ConnectedAnimationService.GetForCurrentView().GetAnimation(CardAnimation);
                if (animation is null)
                    return;
                if (!_motion.Animates || _motion.Reduced)
                {
                    animation.Cancel();
                    return;
                }
                animation.Configuration = new DirectConnectedAnimationConfiguration();
                if (!animation.TryStart(Header))
                    animation.Cancel();
            }
            catch (COMException ex)
            {
                CrashLog.Write("review-arrival", ex); // the page is shown without the card's travel
            }
        });
    }

    private void FocusLater() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (IsLoaded && XamlRoot is not null)
                FocusPrimary();
        });

    private void Play(UIElement element, MotionMoment moment)
    {
        if (_motion.Animates)
            Motion.Appear(element, moment, _motion.Reduced);
    }
}
