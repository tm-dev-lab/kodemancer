using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-13: the Final check page. Plays its motion from <see cref="MotionCatalog"/> (each step of the rerun and each goal resolves
/// with Confirm's 40 ms stagger, the fix card and the outcome appear), hosts M3-10's own panel in the Supervised inset, puts
/// focus on the page's primary action and raises its live regions once per real change (<see cref="LiveAnnouncer"/>). No rule
/// lives here.
/// </summary>
public sealed partial class FinalCheckView : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();
    private FinalCheckPage? _drawn;

    internal FinalCheckView(FinishViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ShowFixDecision();
    }

    public FinishViewModel ViewModel { get; }

    internal void FocusPrimary()
    {
        Control? target = ViewModel.State switch
        {
            FinishState.Empty => EmptyBoardButton,
            FinishState.Failed => RetryButton,
            FinishState.Content when ViewModel.FinalCheck?.Fix is { Waiting: false } => WatchButton,
            FinishState.Content when ViewModel.FinalCheck?.AllMet == true => OpenDeliveryButton,
            FinishState.Content when ViewModel.FinalCheck?.Hold is { CanPlanFix: true } => PlanFixButton,
            FinishState.Content when ViewModel.FinalCheck?.Hold is { NotChecked: true } => HeldCheckAgainButton,
            FinishState.Content when ViewModel.FinalCheck?.Stage is FinalCheckStage.StillNotMet or FinalCheckStage.Declined or FinalCheckStage.NotRun => OpenReportButton,
            FinishState.Content when ViewModel.FinalCheck?.Goals.Count > 0 => CheckDetailsButton,
            _ => null,
        };
        if (target?.Visibility == Visibility.Visible)
            target.Focus(FocusState.Programmatic);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FinishViewModel.State):
                if (ViewModel.State is FinishState.Empty or FinishState.Failed)
                    Play(this, MotionMoment.EmptyOrErrorState);
                _live.Announce(NotShownTitle, ViewModel.State == FinishState.Failed ? FinishText.FeatureNotShown : string.Empty);
                break;
            case nameof(FinishViewModel.FinalCheck):
                Redrawn(ViewModel.FinalCheck);
                break;
            case nameof(FinishViewModel.FixDecision):
                ShowFixDecision();
                break;
            case nameof(FinishViewModel.CheckDetailsOpen) when ViewModel.CheckDetailsOpen:
                Play(CheckDetails, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.FixDetailsOpen) when ViewModel.FixDetailsOpen:
                Play(FixDetails, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.CheckOutcome) when ViewModel.Shown == FinishPageKind.FinalCheck:
                // M3-33: Check again on a held feature answers in its held card.
                _live.Announce(HeldOutcomeText, ViewModel.CheckOutcome);
                break;
            case nameof(FinishViewModel.RerunAnnouncement) when ViewModel.Shown == FinishPageKind.FinalCheck:
                // F-02: a step resolved; the live region's own text is what Narrator says, once, politely.
                _live.Announce(RerunAnnouncementText, ViewModel.RerunAnnouncement);
                break;
        }
    }

    /// <summary>What changed between two drawings: the fix card or the outcome appearing, the badge settling (premium bar 6).</summary>
    private void Redrawn(FinalCheckPage? page)
    {
        var before = _drawn;
        _drawn = page;
        if (page is null || before is null)
            return;
        if (before.Fix is null && page.Fix is not null)
            Play(FixCard, MotionMoment.FinishAppear);
        if (before.OutcomeTitle != page.OutcomeTitle && page.OutcomeTitle.Length > 0)
        {
            Play(OutcomeCard, MotionMoment.FinishAppear);
            _live.Announce(OutcomeTitle, page.OutcomeTitle);
        }
        if (before.Badge != page.Badge && page.Badge.Length > 0)
            Play(BadgeBox, MotionMoment.RerunResolves);
        if (before.Fix?.Title != page.Fix?.Title)
            _live.Announce(FixTitle, page.Fix?.Title ?? string.Empty);
    }

    /// <summary>Each step of the rerun resolves with Confirm's stagger as it is drawn (40 ms apart).</summary>
    private void OnRerunPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_motion.Animates)
            Motion.Staggered(args.Element, MotionMoment.RerunResolves, args.Index, _motion.Reduced);
    }

    /// <summary>The goals resolve with the same stagger when the verdict arrives.</summary>
    private void OnGoalPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_motion.Animates)
            Motion.Staggered(args.Element, MotionMoment.RerunResolves, args.Index, _motion.Reduced);
    }

    /// <summary>M3-10's panel for the proposed fix, in the Supervised inset (the same view model Needs you shows).</summary>
    private void ShowFixDecision() =>
        FixDecisionSlot.Content = ViewModel.FixDecision is { } panel ? new DecisionPanel(panel, _motion) : null;

    private void Play(UIElement element, MotionMoment moment)
    {
        if (_motion.Animates)
            Motion.Appear(element, moment, _motion.Reduced);
    }
}
