using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Fix;

/// <summary>The context card at the top of the fix conversation: the feature, the goals not met, the reviewer's words, Open the report.</summary>
public sealed record FixContextCard(string Line, string Saw)
{
    public bool HasSaw => Saw.Length > 0;

    public string AutomationName => Saw.Length > 0 ? Line + " " + Saw : Line;
}

/// <summary>One numbered line of "Done when".</summary>
public sealed record FixDoneRow(string Number, string Text);

/// <summary>One proposed task: its title, "Builds on the finished work…", and behind details its test and the files it changes.</summary>
public sealed record FixTaskRow(string Number, string Title, string Proof, string Scope)
{
    public string Note { get; } = FixText.BuildsOn;

    public string AutomationName => Number + ". " + Title + ". " + FixText.BuildsOn;
}

/// <summary>A tile of the fix's pane: what was spent and the limit when set. Never an estimate (owner, M3-33).</summary>
public sealed record FixTile(string Caption, string Value, bool Mono)
{
    public string AutomationName => Caption + ": " + Value;
}

/// <summary>The proposed fix as the right pane draws it (gap3/HeldPlanFix 3).</summary>
public sealed record FixPane(string Title, IReadOnlyList<FixDoneRow> DoneWhen, string TasksHeading, string TasksCaption, IReadOnlyList<FixTaskRow> Tasks,
    IReadOnlyList<string> After, IReadOnlyList<FixTile> Tiles);

/// <summary>The fix conversation as drawn. Every word is <see cref="FixText"/>'s or the planner's own (redacted by the engine).</summary>
/// <param name="Explanation">The planner's plain-words explanation, one paragraph each, ending with "The fix is on the right: …".</param>
public sealed record FixPage(string Title, FixContextCard Context, string LookedAt, IReadOnlyList<string> Explanation, IReadOnlyList<string> Changes,
    string Cost, FixPane? Pane)
{
    public bool HasPane => Pane is not null;

    public bool HasLookedAt => LookedAt.Length > 0;
}

/// <summary>M3-33: the fix conversation from the facts. Pure.</summary>
public static class FixDisplay
{
    public static FixPage Page(FixFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var hold = facts.Hold;
        var goals = hold?.Unmet.Select(g => g.Goal).ToList() ?? [];
        var saw = hold?.Unmet is [{ Saw: { Length: > 0 } words }] ? FixText.ReviewerSaw(words) : string.Empty;
        var context = new FixContextCard(FixText.Context(facts.Title, goals, hold?.TestFailed == true), saw);
        var draft = facts.Plan?.Draft;
        // The app's opening line, the planner's paragraphs, then the app's closing line (frame 3).
        List<string> paragraphs = draft is null ? [] : [FixText.WhatWentWrong, .. Paragraphs(draft.Explanation), FixText.OnTheRight(draft.Tasks.Count)];
        var changes = facts.Plan?.Changes.Select(c => FixText.YouAsked + c).ToList() ?? [];
        return new FixPage(facts.Title, context, draft?.LookedAt ?? string.Empty, paragraphs, changes,
            facts.PlanningUsd > 0 ? FixText.PlanningCost(facts.PlanningUsd) : string.Empty, draft is null ? null : Pane(facts, hold, draft.Title));
    }

    private static FixPane Pane(FixFacts facts, HoldFacts? hold, string title)
    {
        var done = (hold?.Unmet.Select(g => g.Goal) ?? []).Append(FixText.StillWorks)
            .Select((t, i) => new FixDoneRow((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), t)).ToList();
        var tasks = facts.DraftTasks.Select((t, i) => new FixTaskRow((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), t.Title,
            FixText.ProvesWith + string.Join(", ", t.Proof) + (t.Setup.Count > 0 ? FixText.PreparedBy + string.Join(", ", t.Setup) : string.Empty), FixText.Changes + string.Join(", ", t.Scope))).ToList();
        var after = new[] { FixText.BuiltOnItsOwn, FixText.CheckRunsAgain(Math.Max(1, facts.Goals.Count)), FixText.ProvenOrHeld };
        return new FixPane(title, done, FixText.TasksHeading(tasks.Count), FixText.TasksCaption(tasks.Count), tasks, after, Tiles(facts));
    }

    /// <summary>"Spent on this feature", "Spending limit" only when one is set, "Extra know-how". Never an estimate.</summary>
    public static IReadOnlyList<FixTile> Tiles(FixFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var tiles = new List<FixTile>
        {
            facts.SpentUsd is { } spent ? new(FixText.SpentOnFeature, FixText.Usd(spent), true) : new(FixText.SpentOnFeature, FinishText.SpendUnknown, false),
        };
        if (facts.CapUsd is { } cap)
            tiles.Add(new(FixText.SpendingLimit, FixText.Usd(cap), true));
        var skills = facts.DraftTasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal).ToList();
        tiles.Add(new(FixText.ExtraKnowHow, skills.Count == 0 ? FixText.NoneNeeded : string.Join(", ", skills), false));
        return tiles;
    }

    private static List<string> Paragraphs(string text) =>
        text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
