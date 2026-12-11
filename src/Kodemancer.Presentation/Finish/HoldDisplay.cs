namespace Kodemancer.Presentation.Finish;

/// <summary>Where a held panel is drawn: each frame of gap3/HeldPlanFix words it its own way.</summary>
public enum HoldPlace
{
    /// <summary>Frames 1 and 5: the Delivery page's right panel.</summary>
    Delivery,

    /// <summary>Frame 2: the Final check page's right panel (the goals are listed on the left).</summary>
    FinalCheck,

    /// <summary>Frame 4: the Needs-you panel.</summary>
    NeedsYou,
}

/// <summary>One goal in "The goal that was not met": the goal verbatim and what the reviewer saw.</summary>
public sealed record HoldGoalRow(string Goal, string Saw)
{
    public bool HasSaw => Saw.Length > 0;

    public string AutomationName => Saw.Length > 0 ? Goal + " " + Saw : Goal;
}

/// <summary>
/// M3-33: a held panel as drawn. One primary: Plan the fix (Open the report beside it), or Check again when the final check could
/// not run (with the quiet "Use another AI service" link to Settings, and no Plan the fix: nothing was found missing).
/// </summary>
/// <param name="Lead">"Plan the fix opens a conversation …" above the three steps (empty where the frame has none).</param>
/// <param name="Info">Frame 5's note: there is nothing to fix yet.</param>
public sealed record HoldPanel(bool NotChecked, string Title, string Body, string GoalsHeading, IReadOnlyList<HoldGoalRow> Goals, string Lead,
    IReadOnlyList<string> Steps, string Info)
{
    public string Safe { get; } = FinishText.KeptSafe;

    public bool HasGoals => Goals.Count > 0;

    public bool HasSteps => Steps.Count > 0;

    public bool HasInfo => Info.Length > 0;

    public bool CanPlanFix => !NotChecked;

    public string Crumb { get; init; } = string.Empty;

    /// <summary>Drawn on the Final check page (frame 2: the red warning glyph; amber elsewhere).</summary>
    public bool OnFinalCheck { get; init; }
}

public static class HoldDisplay
{
    public static readonly IReadOnlyList<string> Steps = [FinishText.StepAgree, FinishText.StepChecked, FinishText.StepAdded];

    public static HoldPanel Panel(HoldFacts hold, HoldPlace place, string feature)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(feature);
        var goals = place == HoldPlace.FinalCheck ? [] : Goals(hold);
        var heading = goals.Count == 0 ? string.Empty : FinishText.GoalsBoxHeading(goals.Count);
        var info = hold.NotChecked ? FinishText.NothingToFixYet : string.Empty;
        return place switch
        {
            HoldPlace.FinalCheck => new HoldPanel(hold.NotChecked, FinishText.HoldCheckTitle(hold), FinishText.HoldCheckBody(hold), heading, goals,
                hold.NotChecked ? string.Empty : FinishText.PlanFixLead, hold.NotChecked ? [] : Steps, info) { OnFinalCheck = true },
            HoldPlace.NeedsYou => new HoldPanel(hold.NotChecked, FinishText.HoldPanelTitle(feature, hold), FinishText.HoldNeedsBody(hold), heading, goals,
                string.Empty, [], info) { Crumb = FinishText.HoldCrumb(feature) },
            _ => new HoldPanel(hold.NotChecked, FinishText.HoldTitle(hold), FinishText.HoldWhy(hold), heading, goals,
                hold.NotChecked ? string.Empty : FinishText.PlanFixLead, hold.NotChecked ? [] : Steps, info),
        };
    }

    public static IReadOnlyList<HoldGoalRow> Goals(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.Unmet.Select(g => new HoldGoalRow(g.Goal, g.Saw is { Length: > 0 } saw ? FinishText.ReviewerSaw(saw) : string.Empty)).ToList();
    }
}
