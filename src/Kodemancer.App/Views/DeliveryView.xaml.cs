using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-13: the Delivery page. When the feature reaches the user's branch while the page is watched, the Proof moment plays (the
/// hairline sweeps the card's top edge, 320 ms, and the headline settles; premium bar 2). The task rows resolve with Confirm's
/// stagger, the fallback and the details appear; Check again's outcome, Copied and the error are said once. No rule lives here.
/// </summary>
public sealed partial class DeliveryView : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal DeliveryView(FinishViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ProofMoment += PlayProofMoment;
    }

    public FinishViewModel ViewModel { get; }

    internal void FocusPrimary()
    {
        Control? target = ViewModel.State switch
        {
            FinishState.Empty => EmptyBoardButton,
            FinishState.Failed => RetryButton,
            FinishState.Content when ViewModel.Delivery?.WaitingForIdentity == true => AddIdentityButton,
            FinishState.Content when ViewModel.Delivery?.Stage == DeliveryStage.LeftAsIs => CheckAgainButton,
            FinishState.Content when ViewModel.Delivery?.Hold is { NotChecked: true } => HeldCheckAgainButton,
            FinishState.Content when ViewModel.Delivery?.IsHeld == true => PlanFixButton,
            FinishState.Content when ViewModel.Delivery?.Stage == DeliveryStage.Delivered => OpenReportButton,
            _ => null,
        };
        if (target?.Visibility == Visibility.Visible)
            target.Focus(FocusState.Programmatic);
    }

    /// <summary>The Proof moment on the feature's card; Narrator hears the new headline once (it is a polite live region).</summary>
    private void PlayProofMoment()
    {
        _live.Announce(Headline, ViewModel.Delivery?.Headline ?? string.Empty);
        if (!_motion.Animates)
            return;
        Motion.Appear(ProvenBadge, MotionMoment.DeliveryProof, _motion.Reduced);
        Motion.Sweep(DeliverySweep, MotionMoment.DeliveryProof, _motion.Reduced);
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
            case nameof(FinishViewModel.Delivery) when ViewModel.Delivery?.IsLeftAsIs == true:
                Play(FallbackCard, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.Delivery) when ViewModel.Delivery?.IsHeld == true:
                Play(HeldCard, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.CommitsOpen) when ViewModel.CommitsOpen:
                Play(CommitDetails, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.CommandOpen) when ViewModel.CommandOpen:
                Play(CommandDetails, MotionMoment.FinishAppear);
                break;
            case nameof(FinishViewModel.CheckOutcome):
                if (ViewModel.CheckOutcome.Length > 0)
                    Play(ViewModel.Delivery?.IsHeld == true ? HeldOutcomeText : CheckOutcomeText, MotionMoment.FinishAppear);
                // M3-33: a held feature's Check again answers in its held card (the fallback card is collapsed then).
                _live.Announce(ViewModel.Delivery?.IsHeld == true ? HeldOutcomeText : CheckOutcomeText, ViewModel.CheckOutcome);
                break;
            case nameof(FinishViewModel.Copied) when ViewModel.Copied:
                Play(CopyButton, MotionMoment.SettingSaved);
                break;
            case nameof(FinishViewModel.CopyOutcome):
                _live.Announce(CopyOutcomeText, ViewModel.CopyOutcome); // "Copied" said once (review round 1)
                break;
            case nameof(FinishViewModel.SavedBarOpen):
                // M3-38 (G3): the bar's words, said once when it appears; a closed bar forgets them.
                SavedLeadRun.Text = IdentityText.SavedLead;
                SavedRestRun.Text = ViewModel.SavedRest;
                if (ViewModel.SavedBarOpen)
                    Play(SavedBar, MotionMoment.SettingSaved);
                _live.Announce(SavedText, ViewModel.SavedBarOpen ? IdentityText.SavedLead + ViewModel.SavedRest : string.Empty);
                break;
        }
    }

    private void OnRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_motion.Animates)
            Motion.Staggered(args.Element, MotionMoment.RerunResolves, args.Index, _motion.Reduced);
    }

    private void Play(UIElement element, MotionMoment moment)
    {
        if (_motion.Animates)
            Motion.Appear(element, moment, _motion.Reduced);
    }
}
