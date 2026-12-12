using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Finish;

/// <summary>The dot of one "How it went" event: done (accent), a bump (warning), delivered (success).</summary>
public enum EventTone
{
    Done,
    Bump,
    Delivered,
}

/// <summary>One of "How it went"'s four human events: its time, what happened and the line under it.</summary>
public sealed record ReportEvent(string Time, string Title, string Sub, EventTone Tone)
{
    public string AutomationName => Time + ", " + Title + ", " + Sub;
}

/// <summary>One line of "Worth knowing": an info note (a reviewer's observation, a missing price) or the all-clear.</summary>
public sealed record WorthLine(string Text, bool Info);

/// <summary>One task behind "Show details": "T01 · Turn each invoice into a CSV row · 1 try · gpt-5.2 · 3f2a9c1 · $0.92".</summary>
public sealed record ReportTaskRow(string Line);

/// <summary>The final report as drawn (gap2/FinalReport). Built from saved facts only, so a reopen draws the same report.</summary>
public sealed record ReportPage(
    bool Ready,
    string Crumb,
    string Headline,
    string Lede,
    bool AllMet,
    IReadOnlyList<Tile> Tiles,
    IReadOnlyList<GoalRow> Goals,
    IReadOnlyList<ReportEvent> Events,
    IReadOnlyList<WorthLine> Worth,
    bool OfferAutonomous,
    IReadOnlyList<ReportTaskRow> Tasks,
    string ReportPath)
{
    public static ReportPage NotReady { get; } = new(false, string.Empty, string.Empty, string.Empty, false, [], [], [], [], false, [], string.Empty);

    /// <summary>M3-35 review F2: the models with no price, one sentence each, behind Show details and in the saved file.</summary>
    public IReadOnlyList<string> UnpricedDetails { get; init; } = [];

    /// <summary>M3-22i (gap5 FinalReportTryIt): "Try it", under the headline; null when nothing confirmed can be tried.</summary>
    public TryItSection? TryIt { get; init; }
}

/// <summary>M3-13: the final report from the facts, and the same report as a Markdown file ("Save as a file").</summary>
public static class ReportDisplay
{
    /// <summary>The report's place in the project (proposed by gap2/FinalReport's notes): <c>.kodemancer/reports/&lt;id&gt;.md</c>.</summary>
    public static string RelativePath(string specId) => Path.Combine(".kodemancer", "reports", specId + ".md");

    public static ReportPage Page(FinishFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.IsCompleted)
            return ReportPage.NotReady;
        var onMain = FinalJudgement.OnBranch(facts);
        var branch = FinalJudgement.Branch(facts);
        var held = facts.Handoff?.IsHeld == true;
        var allMet = DeliveryDisplay.AllMet(facts);
        var at = facts.Handoff?.At ?? facts.Final?.At;
        var crumb = at is { } when && when.ToLocalTime().Date == now.ToLocalTime().Date
            ? FinishText.FinishedToday(facts.Title, when.ToLocalTime())
            : FinishText.ReviewCrumb + " › " + (at is { } a ? FinishText.FinishedAt(facts.Title, a.ToLocalTime()) : facts.Title);
        var tiles = DeliveryDisplay.Tiles(facts).ToList();
        if (facts.ApprovedAt is { } approved && at is { } end)
            tiles[^1] = new Tile(FinishText.Duration(end - approved), FinishText.FromPlanToDelivery);
        var goals = FinalCheckDisplay.Page(facts, RerunProgress.None).Goals;
        var lede = facts.Final?.Status == FinalVerificationStatus.Unavailable ? FinishText.CheckNotRun + ". " + FinishText.CheckNotRunBody(onMain, branch)
            : facts.NoFinalCheck ? FinishText.NoCheckLede(facts.Goals.Count == 0) + " " + FinishText.NothingPushed // F-05
            : (allMet ? FinishText.ReportBodyProven : FinishText.NothingPushed);
        var headline = facts.NoFinalCheck ? FinishText.NoCheckHeadline(facts.Title, onMain, branch) : FinishText.ReportHeadline(facts.Title, allMet, onMain, held, branch);
        return new ReportPage(true, crumb, headline, lede, allMet, tiles, goals,
            Events(facts, onMain, branch), Worth(facts, goals, branch), !facts.Autonomous, TaskRows(facts), RelativePath(facts.SpecId))
        {
            UnpricedDetails = DeliveryDisplay.UnpricedDetailsOf(facts),
            TryIt = TryItDisplay.Section(facts),
        };
    }

    private static List<ReportEvent> Events(FinishFacts facts, bool onMain, string branch)
    {
        var events = new List<(DateTimeOffset At, ReportEvent Event)>();
        if (facts.ApprovedAt is { } approved)
            events.Add((approved, new(FinishText.Time(approved.ToLocalTime()), FinishText.YouApprovedPlan, FinishText.TasksCount(facts.Planned.Count), EventTone.Done)));
        if (facts.RetriedAt is { } retried)
            events.Add((retried, new(FinishText.Time(retried.ToLocalTime()), FinishText.Retried(facts.Retried), FinishText.RetriedSub, EventTone.Bump)));
        if (facts.Final is { Fix: not null } final)
        {
            var sub = final.Status == FinalVerificationStatus.Passed
                ? (final.ConfirmedBy == FinalFixConfirmedBy.Mode ? FinishText.FixedByItself : FinishText.FixedAfterYou)
                : FinishText.NotFixed;
            var gapAt = final.At;
            events.Add((gapAt, new(FinishText.Time(gapAt.ToLocalTime()), FinishText.FinalCheckFoundGap, sub, EventTone.Bump)));
        }
        if (facts.Handoff is { IsHeld: true } kept) // M3-13: not delivered: kept off the user's branch, and why
            events.Add((kept.At, new(FinishText.Time(kept.At.ToLocalTime()), FinishText.HeldEvent,
                FinishText.HeldEventSub(kept.Code == Core.Delivery.Runner.HandoffCodes.HeldNotChecked), EventTone.Bump)));
        else if (facts.Handoff is { } handoff)
            events.Add((handoff.At, new(FinishText.Time(handoff.At.ToLocalTime()), FinishText.DeliveredEvent, onMain ? FinishText.AddedToYourProject : FinishText.NotAddedYet,
                onMain ? EventTone.Delivered : EventTone.Bump)));
        return events.OrderBy(e => e.At).Select(e => e.Event).ToList();
    }

    private static List<WorthLine> Worth(FinishFacts facts, IReadOnlyList<GoalRow> goals, string branch)
    {
        var lines = new List<WorthLine>();
        // F-03: what is waiting is said, never "nothing is waiting" while the work is not on the user's branch.
        if (facts.Handoff is { IsHeld: true })
            lines.Add(new WorthLine(FinishText.HeldWorth(facts.Hold?.NotChecked == true), true));
        else if (facts.Handoff is { IsDelivered: false })
            lines.Add(new WorthLine(FinishText.LeftAsItWasWorth, true));
        lines.AddRange(goals.Where(g => g.Tone != GoalTone.Met).Select(g => new WorthLine(FinishText.NotProvenNote(g.Text), true)));
        lines.AddRange(facts.Observations.Select(o => new WorthLine(o, true)));
        lines.AddRange(DeliveryDisplay.Unpriced(facts).Select(u => new WorthLine(u, true)));
        if (facts.Handoff is null or { IsDelivered: true })
            lines.Add(new WorthLine(FinishText.NothingWaiting, false));
        return lines;
    }

    private static List<ReportTaskRow> TaskRows(FinishFacts facts) => facts.Tasks.Select(t => new ReportTaskRow(string.Join(" · ",
        new[]
        {
            t.TaskId, t.Title, FinishText.Tries(Math.Max(1, t.Tries)), t.Models.Count > 0 ? string.Join(", ", t.Models) : null,
            t.Commit is { } c ? FinishText.Sha(c) : null, t.Usd is { } u ? FinishText.Usd(u) : null,
        }.OfType<string>()))).ToList();

    /// <summary>The report as Markdown, the same words as the page (the file "Save as a file" writes).</summary>
    public static string Markdown(ReportPage page, FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(facts);
        var md = new StringBuilder();
        md.Append("# ").AppendLine(page.Headline).AppendLine();
        md.AppendLine(page.Lede).AppendLine();
        foreach (var tile in page.Tiles)
            md.Append("- ").Append(tile.Value).Append(' ').AppendLine(tile.Caption);
        md.AppendLine();
        md.Append(TryItDisplay.Markdown(page.TryIt)); // M3-22i: right under the headline, as on the page
        md.Append("## ").AppendLine(FinishText.WhatYouAskedFor).AppendLine();
        foreach (var goal in page.Goals)
        {
            md.Append("- ").Append(goal.Tone == GoalTone.Met ? "[x] " : "[ ] ").AppendLine(goal.Text); // F-01: never [x] unless judged met
            if (goal.Note.Length > 0)
                md.Append("  ").AppendLine(goal.Note);
        }
        md.AppendLine().Append("## ").AppendLine(FinishText.HowItWent).AppendLine();
        foreach (var e in page.Events)
            md.Append("- ").Append(e.Time).Append(' ').Append(e.Title).Append(": ").AppendLine(e.Sub);
        md.AppendLine().Append("## ").AppendLine(FinishText.WorthKnowing).AppendLine();
        foreach (var w in page.Worth)
            md.Append("- ").AppendLine(w.Text);
        md.AppendLine().Append("## ").AppendLine(FinishText.TasksHeading).AppendLine();
        foreach (var t in page.Tasks)
            md.Append("- ").AppendLine(t.Line);
        if (page.UnpricedDetails.Count > 0)
        {
            md.AppendLine().Append("## ").AppendLine(FinishText.NoPriceHeading).AppendLine();
            foreach (var u in page.UnpricedDetails)
                md.Append("- ").AppendLine(u);
        }
        if (facts.Final?.Proofs is { Count: > 0 } proofs)
        {
            md.AppendLine().Append("## ").AppendLine(FinishText.TestsRunAgain).AppendLine();
            foreach (var p in proofs)
                md.Append("- `").Append(p.Command).Append("` ").Append(FinishText.Exit(p.ExitCode, p.TimedOut)).Append(", ")
                    .AppendLine(FinishText.Seconds(p.DurationMs));
        }
        return md.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Writes the report into the project; the full path, or the coded error.</summary>
    public static Result<string, PresentationError> Save(string root, ReportPage page, FinishFacts facts)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var path = Path.Combine(Path.GetFullPath(root), RelativePath(facts.SpecId));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, Markdown(page, facts), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PresentationError(FinishCodes.ReportNotSaved, ex.Message);
        }
    }
}
