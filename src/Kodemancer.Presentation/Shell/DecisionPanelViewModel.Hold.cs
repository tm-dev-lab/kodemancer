using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-33 (gap3/HeldPlanFix 4): a feature on hold in Needs you. Not one of the runner's options: each choice opens a page or
/// starts the app's own run. Plan the fix (primary) and Open the report; when the final check could not run, Check again
/// (primary) and the quiet "Use another AI service" link to Settings, and no Plan the fix.
/// </summary>
public sealed partial class DecisionPanelViewModel
{
    /// <summary>Plan the fix: Conversation on the feature's fix.</summary>
    public const string PlanFixOption = "plan_fix";

    /// <summary>Check again: the final check runs once more (the app's run).</summary>
    public const string CheckFinalOption = "check_final_again";

    /// <summary>"Use another AI service": Settings.</summary>
    public const string SettingsOption = "open_settings";

    private HoldPanel? _hold;

    /// <summary>The held panel (the goal and the reviewer's words, the kept-safe line, frame 5's note); null for any other wait.</summary>
    public HoldPanel? Hold => _hold ??= Kind == WaitKind.Held && Item.Item?.Facts?.Hold is { } hold ? HoldDisplay.Panel(hold, HoldPlace.NeedsYou, Item.Feature) : null;

    public bool IsHeld => Hold is not null;

    /// <summary>The held feature's secondary is a quiet link (Use another AI service), not a button.</summary>
    public bool SecondaryIsLink => Secondary?.Option == SettingsOption;

    private static (string Title, string Body, WaitChoice Primary, WaitChoice Secondary) HeldChoices(WaitItem item)
    {
        if (item.Item?.Facts?.Hold is not { } hold) // a state from before M3-33 without its facts: the report and the check
            return (item.Title, NeedsYouText.HeldBody(item.Item?.Facts?.BaseBranch ?? "main", item.Item?.Code == Core.Delivery.Runner.HandoffCodes.HeldNotChecked),
                new WaitChoice(OpenReportOption, NeedsYouText.HeldOpenReport, false),
                new WaitChoice(SeeCheckOption, NeedsYouText.HeldSeeCheck, false));
        return hold.NotChecked
            ? (FinishText.HoldPanelTitle(item.Feature, hold), FinishText.HoldNeedsBody(hold), new WaitChoice(CheckFinalOption, FinishText.CheckAgain, false),
                new WaitChoice(SettingsOption, FinishText.UseAnotherService, false))
            : (FinishText.HoldPanelTitle(item.Feature, hold), FinishText.HoldNeedsBody(hold), new WaitChoice(PlanFixOption, FinishText.PlanTheFix, false),
                new WaitChoice(OpenReportOption, FinishText.OpenTheReport, false));
    }
}
