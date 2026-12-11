using Kodemancer.Presentation.Finish;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-13: the x:Bind functions of the Final check, Delivery and Final report pages. Visibility only; no rule lives here.</summary>
public static partial class Ui
{
    public static Visibility FinishEmpty(FinishState state) => Show(state == FinishState.Empty);

    public static Visibility FinishLoading(FinishState state, bool skeleton) => Show(state == FinishState.Loading && skeleton);

    public static Visibility FinishFailed(FinishState state) => Show(state == FinishState.Failed);

    public static Visibility FinishContent(FinishState state) => Show(state == FinishState.Content);

    /// <summary>Gap2/StatesB's empty state: "Starts when every task is finished", or (review F-05) "No final check ran".</summary>
    public static Visibility CheckNotYet(FinalCheckPage? page) => Show(page?.Stage is FinalCheckStage.NotYet or FinalCheckStage.None);

    /// <summary>The check page itself (goals, tests, the fix or the outcome): every stage but "not yet" and "none".</summary>
    public static Visibility CheckShown(FinalCheckPage? page) => Show(page is not null && page.Stage is not (FinalCheckStage.NotYet or FinalCheckStage.None));

    public static Visibility CheckRerunning(FinalCheckPage? page) => Show(page?.Stage == FinalCheckStage.Rerunning);

    public static Visibility CheckGoals(FinalCheckPage? page) => Show(page is { Goals.Count: > 0 });

    public static Visibility CheckOutcome(FinalCheckPage? page) => Show(page is { OutcomeTitle.Length: > 0 } && page.Stage is not (FinalCheckStage.NotYet or FinalCheckStage.None));

    /// <summary>The outcome is a problem (still not met, declined, not run): the warning glyph and "Open the report".</summary>
    public static Visibility CheckProblem(FinalCheckPage? page) =>
        Show(page?.Stage is FinalCheckStage.StillNotMet or FinalCheckStage.Declined or FinalCheckStage.NotRun);

    public static Visibility CheckAllMet(FinalCheckPage? page) => Show(page is { AllMet: true });

    public static Visibility BadgeError(FinalCheckPage? page) => Show(page is { Badge.Length: > 0, BadgeIsError: true });

    public static Visibility BadgeOk(FinalCheckPage? page) => Show(page is { Badge.Length: > 0, BadgeIsError: false });

    public static Visibility TestsPassed(FinalCheckPage? page) => Show(page is { TestsLine.Length: > 0, TestsFailed: false });

    public static Visibility TestsFailed(FinalCheckPage? page) => Show(page is { TestsLine.Length: > 0, TestsFailed: true });

    public static Visibility FixShown(FinalCheckPage? page) => Show(page?.Fix is not null);

    /// <summary>The fix card while it runs (Guided, Autonomous, or after the person's yes).</summary>
    public static Visibility FixRunning(FinalCheckPage? page) => Show(page?.Fix is { Waiting: false });

    /// <summary>Frame 7's Supervised inset: the fix waits for the person (M3-10's own panel inside).</summary>
    public static Visibility FixWaiting(FinalCheckPage? page) => Show(page?.Fix is { Waiting: true });

    public static Visibility RowPassed(RowState state) => Show(state == RowState.Passed);

    public static Visibility RowFailed(RowState state) => Show(state == RowState.Failed);

    public static Visibility RowRunning(RowState state) => Show(state == RowState.Running);

    public static Visibility RowPending(RowState state) => Show(state is RowState.Pending or RowState.NotRun);

    public static Visibility GoalMet(GoalTone tone) => Show(tone == GoalTone.Met);

    public static Visibility GoalNotMet(GoalTone tone) => Show(tone == GoalTone.NotMet);

    public static Visibility GoalUnverified(GoalTone tone) => Show(tone is GoalTone.Unverified or GoalTone.NotChecked);

    public static Visibility ProofFailed(bool failed) => Show(failed);

    public static Visibility DeliveryNotYet(DeliveryPage? page) => Show(page?.Stage == DeliveryStage.NotYet);

    public static Visibility DeliveryPutting(DeliveryPage? page) => Show(page is { Stage: DeliveryStage.Putting, WaitingForIdentity: false });

    /// <summary>M3-38 (gap3/GitName): the delivery waits for the person's name and email.</summary>
    public static Visibility DeliveryIdentity(DeliveryPage? page) => Show(page is { WaitingForIdentity: true });

    /// <summary>G1's waiting steps, or G3's once the name and email are saved (the hand-off decided again).</summary>
    public static Visibility IdentityWaiting(bool resuming) => Hide(resuming);

    /// <summary>The feature's card (main/Handoff, left): delivered, or finished with main left as it was.</summary>
    public static Visibility DeliveryCard(DeliveryPage? page) => Show(page?.Stage is DeliveryStage.Delivered or DeliveryStage.LeftAsIs or DeliveryStage.Held);

    /// <summary>The fallback card: left as it was, or (M3-13) held because the final check did not prove the feature.</summary>
    public static Visibility DeliveryLeft(DeliveryPage? page) => Show(page is { IsLeftAsIs: true });

    /// <summary>Check again only where something stood in the way (never for a held feature).</summary>
    public static Visibility DeliveryCanCheck(DeliveryPage? page) => Show(page is { CanCheckAgain: true });

    public static Visibility DeliveryProven(DeliveryPage? page) => Show(page is { Proven: true });

    /// <summary>Delivered with goals not met (the second failure): the way to the final check's evidence; never when no final check ran (F-05).</summary>
    public static Visibility DeliveryUnproven(DeliveryPage? page) => Show(page is { Stage: DeliveryStage.Delivered or DeliveryStage.Held, Proven: false, NoFinalCheck: false });

    public static Visibility HasItems(int count) => Show(count > 0);

    public static Visibility EventDone(EventTone tone) => Show(tone == EventTone.Done);

    public static Visibility EventBump(EventTone tone) => Show(tone == EventTone.Bump);

    public static Visibility EventDelivered(EventTone tone) => Show(tone == EventTone.Delivered);

    public static Visibility WorthInfo(bool info) => Show(info);

    public static Visibility WorthOk(bool info) => Show(!info);

    // The "Show details · …" toggles: their words closed, "Hide details" open.
    public static string CheckDetailsLabel(bool open) => open ? FinishText.HideDetails : FinishText.CheckDetails;

    public static string FixDetailsLabel(bool open) => open ? FinishText.HideDetails : FinishText.FixDetails;

    public static string CommitsLabel(bool open) => open ? FinishText.HideDetails : FinishText.CommitsDetails;

    public static string CommandLabel(bool open) => open ? FinishText.HideDetails : FinishText.CommandDetails;

    public static string ReportDetailsLabel(bool open) => open ? FinishText.HideDetails : FinishText.ReportDetails;

    public static Visibility ReportShown(ReportPage? page) => Show(page is { Ready: true });

    public static Visibility ReportNotReady(ReportPage? page) => Show(page is null || !page.Ready);

    public static Visibility ReportOffer(ReportPage? page) => Show(page is { Ready: true, OfferAutonomous: true });
}
