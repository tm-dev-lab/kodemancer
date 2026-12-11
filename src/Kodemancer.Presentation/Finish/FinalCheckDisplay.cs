using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Presentation.Finish;

/// <summary>Where the final check stands (main/FinalCheck and gap2/StatesB's column 7).</summary>
public enum FinalCheckStage
{
    /// <summary>Not every task is finished yet ("Starts when every task is finished").</summary>
    NotYet,

    /// <summary>Every task is finished and the check has not saved a verdict yet: the tests run again, then the reviewer.</summary>
    Rerunning,

    /// <summary>A verdict is saved: all met, or a goal not met with its fix task.</summary>
    Checked,

    /// <summary>The fix did not solve it (the second failure): the feature finished with the goal reported as missing.</summary>
    StillNotMet,

    /// <summary>The person chose to finish without the fix.</summary>
    Declined,

    /// <summary>The check could not run; the feature finished with a notice.</summary>
    NotRun,

    /// <summary>
    /// M3-13 review F-05: no final check: the plan has no overall goals (the engine skips the check), or the feature finished
    /// without one (the command line without <c>--final-verification</c>, a feature delivered before the app ran it).
    /// </summary>
    None,
}

public enum RowState
{
    Pending,
    Running,
    Passed,
    Failed,

    /// <summary>Never ran: an earlier test failed and the check stopped there (DLV-095 stops at the first failure).</summary>
    NotRun,
}

public enum GoalTone
{
    Met,
    NotMet,
    Unverified,

    /// <summary>Review F-01: never judged, because a test failed first (or the check could not run).</summary>
    NotChecked,
}

/// <summary>One goal of "What you asked for": the goal, the evidence or the reason under it.</summary>
public sealed record GoalRow(string Text, string Note, GoalTone Tone, string AutomationName);

/// <summary>One step of "Running every test again" (gap2/StatesB): a task's tests, in plain words.</summary>
public sealed record RerunRow(string Title, RowState State, string AutomationName);

/// <summary>One proof command behind "Show details" (frame 7's table).</summary>
public sealed record ProofRow(string Tasks, string Command, string Result, string Time, bool Failed);

/// <summary>The fix task's card and what surrounds it (main/FinalCheck; frame 7's Supervised inset when it waits for the person).</summary>
/// <param name="Waiting">Proposed and not answered: the Supervised inset with its two choices.</param>
/// <param name="Automatic">The mode confirmed it by itself (Guided, Autonomous): "Fix confirmed automatically" behind details.</param>
public sealed record FixPanel(string Title, string Body, string Status, string TaskTitle, string DoneWhen, bool Waiting, bool Automatic,
    string DetailId, string Scope, string ProofLine, string ConfirmedWord, string ConfirmedLine, string FixTaskId);

/// <summary>The page as drawn: every word is <see cref="FinishText"/>'s.</summary>
public sealed record FinalCheckPage(
    FinalCheckStage Stage,
    string Crumb,
    string Badge,
    bool BadgeIsError,
    string GoalsCaption,
    IReadOnlyList<GoalRow> Goals,
    string TestsLine,
    bool TestsFailed,
    string RerunTitle,
    IReadOnlyList<RerunRow> Rerun,
    string RerunProgress,
    string RerunHeader,
    IReadOnlyList<ProofRow> Proofs,
    string ReviewedBy,
    FixPanel? Fix,
    string OutcomeTitle,
    string OutcomeBody)
{
    public bool HasFix => Fix is not null;

    /// <summary>M3-33 (gap3/HeldPlanFix 2): the feature is on hold: this panel, with Plan the fix, replaces the outcome card.</summary>
    public HoldPanel? Hold { get; init; }

    public bool IsHeld => Hold is not null;

    public bool AllMet => Stage == FinalCheckStage.Checked && Fix is null;
}

/// <summary>
/// M3-13: the Final check page from the facts and, while the tests run again, the live progress of the run the app hosts
/// (<see cref="RerunProgress"/>). After a reopen there are no events: the steps show as waiting, never guessed.
/// </summary>
public static class FinalCheckDisplay
{
    public static FinalCheckPage Page(FinishFacts facts, RerunProgress live)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(live);
        var final = facts.Final;
        var stage = StageOf(facts);
        var goals = Goals(facts);
        var unjudged = FinalJudgement.Unjudged(facts);
        var notRun = final?.Status == FinalVerificationStatus.Unavailable;
        var notMet = goals.Count(g => g.Tone is GoalTone.NotMet or GoalTone.Unverified);
        var planned = facts.Planned.Count;
        var proofFailed = FinalJudgement.ProofFailed(final);
        var branch = FinalJudgement.Branch(facts);
        var onBranch = FinalJudgement.OnBranch(facts);
        var testsLine = final is null || final.Status == FinalVerificationStatus.Unavailable ? string.Empty
            : proofFailed ? FinishText.TestsFailedAgain(FailedTask(facts, final)) : FinishText.TestsPassedAgain(planned);
        var rerun = Rerun(facts, live);
        var done = rerun.Count(r => r.State == RowState.Passed);
        var (outcomeTitle, outcomeBody) = stage switch
        {
            FinalCheckStage.NotYet => (FinishText.StartsWhenFinished, FinishText.StartsWhenBody(facts.DeliveredCount, planned)),
            FinalCheckStage.None => facts.Goals.Count == 0 ? (FinishText.NoGoalsTitle, FinishText.NoGoalsBody) : (FinishText.NoCheckTitle, FinishText.NoCheckBody),
            FinalCheckStage.StillNotMet => (unjudged ? FinishText.StillFailing : FinishText.StillNotMet(Math.Max(1, notMet)), FinishText.StillNotMetBody(onBranch, branch)),
            FinalCheckStage.Declined => (unjudged ? FinishText.FailsDeclined : FinishText.NotMetDeclined(Math.Max(1, notMet)), FinishText.DeclinedBody(onBranch, branch)),
            FinalCheckStage.NotRun => (FinishText.CheckNotRun, FinishText.CheckNotRunBody(onBranch, branch)),
            FinalCheckStage.Checked when notMet == 0 && !unjudged => (FinishText.AllMetTitle, facts.IsCompleted ? FinishText.AllMetDone : FinishText.AllMetGoingOn),
            _ => (string.Empty, string.Empty),
        };
        var rerunTitle = !facts.Running ? FinishText.WaitingToRun : live.Reviewing ? FinishText.ReviewerChecks : FinishText.RunningEveryTest;
        // F-01: goals never judged get no "n of n" count; the failed test is the headline.
        var badge = stage is FinalCheckStage.NotYet or FinalCheckStage.Rerunning or FinalCheckStage.None || goals.Count == 0 ? string.Empty
            : unjudged ? (notRun ? FinishText.NotCheckedWord : FinishText.TestFailedBadge) : FinishText.GoalsBadge(notMet, goals.Count);
        return new FinalCheckPage(stage, FinishText.CheckCrumb(facts.Title, planned), badge,
            notMet > 0 || unjudged, unjudged ? (notRun ? FinishText.GoalsCaptionNotRun : FinishText.GoalsCaptionTestFailed) : FinishText.GoalsCaption(goals.Count - notMet, goals.Count), goals, testsLine, proofFailed,
            rerunTitle, rerun, FinishText.Progress(done, rerun.Count), Header(facts), ProofRows(facts),
            facts.ReviewerModel is { } m ? FinishText.ReviewedBy(m) : string.Empty, stage == FinalCheckStage.Checked ? Fix(facts) : null,
            outcomeTitle, outcomeBody)
        {
            Hold = facts.Hold is { } hold && stage is not (FinalCheckStage.Rerunning or FinalCheckStage.NotYet) ? HoldDisplay.Panel(hold, HoldPlace.FinalCheck, facts.Title) : null,
        };
    }

    public static FinalCheckStage StageOf(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var final = facts.Final;
        if (final is null)
            return facts.NoFinalCheck || facts.Goals.Count == 0 ? FinalCheckStage.None : facts.AtFinalCheck ? FinalCheckStage.Rerunning : FinalCheckStage.NotYet;
        return final.Status switch
        {
            // Review round 2: Check again on a check that could not run reruns it: while that run is live, the tests run again.
            FinalVerificationStatus.Unavailable when facts.Running => FinalCheckStage.Rerunning,
            FinalVerificationStatus.Unavailable => FinalCheckStage.NotRun,
            FinalVerificationStatus.Failed when final.Fix is not null && final.ConfirmedBy is not null => FinalCheckStage.StillNotMet,
            // M3-33: after a fix the person approved, a failed check is a second failure too (no automatic fix is made again).
            FinalVerificationStatus.Failed when facts.Fixes.Count > 0 => FinalCheckStage.StillNotMet,
            // M3-33: an approved fix re-arms the check: it waits for the fix tasks, then runs again on every goal.
            FinalVerificationStatus.FixPlanned => facts.AtFinalCheck ? FinalCheckStage.Rerunning : FinalCheckStage.NotYet,
            FinalVerificationStatus.Failed => FinalCheckStage.Declined,
            // A confirmed fix that is delivered is being checked once more (the same verdict stays saved until then).
            FinalVerificationStatus.FixConfirmed when facts.FixTask is { IsDelivered: true } => FinalCheckStage.Rerunning,
            _ => FinalCheckStage.Checked,
        };
    }

    /// <summary>Each goal with its verdict: the saved judgement, else (files from before M3-13) the unmet list; met goals say how they were checked.</summary>
    private static List<GoalRow> Goals(FinishFacts facts)
    {
        var final = facts.Final;
        if (final is null) // F-05: finished with no final check: the goals are listed as not checked (the report), never met
            return facts.NoFinalCheck ? facts.Goals.Select(g => new GoalRow(g.Text, FinishText.NoCheckNote, GoalTone.NotChecked, $"{FinishText.NotCheckedWord}: {g.Text}. {FinishText.NoCheckNote}")).ToList() : [];
        if (FinalJudgement.Unjudged(facts))
        {
            var why = final.Status == FinalVerificationStatus.Unavailable ? FinishText.NotCheckedNoteNoRun : FinishText.NotCheckedNote;
            return facts.Goals.Select(g => new GoalRow(g.Text, why, GoalTone.NotChecked, $"{FinishText.NotCheckedWord}: {g.Text}. {why}")).ToList();
        }
        return facts.Goals.Select(g =>
        {
            var judged = final.Criteria.FirstOrDefault(c => c.Ref == g.Ref);
            var tone = judged?.Status switch
            {
                FinalCriterionStatus.Met => GoalTone.Met,
                FinalCriterionStatus.Unverified => GoalTone.Unverified,
                FinalCriterionStatus.NotMet => GoalTone.NotMet,
                _ => final.Unmet.Any(u => u.StartsWith(g.Ref + ":", StringComparison.Ordinal)) ? GoalTone.NotMet
                    : final.Pending.Any(u => u.StartsWith(g.Ref + ":", StringComparison.Ordinal)) ? GoalTone.Unverified : GoalTone.Met,
            };
            var note = tone switch
            {
                GoalTone.NotMet => judged?.Evidence is { } why ? FinishText.NotMetPrefix + why : FinishText.NotMetNoReason,
                GoalTone.Unverified => FinishText.NotProvenPrefix + FinishText.NotProvenBody,
                _ => judged?.Evidence ?? string.Empty,
            };
            var word = FinishText.GoalWord(tone);
            return new GoalRow(g.Text, note, tone, $"{word}: {g.Text}{(note.Length > 0 ? ". " + note : string.Empty)}");
        }).ToList();
    }

    /// <summary>One step per planned task: passed once each of its commands passed, failed when one failed; a saved rerun wins over live events.</summary>
    private static List<RerunRow> Rerun(FinishFacts facts, RerunProgress live)
    {
        var saved = facts.Final is { } f && StageOf(facts) != FinalCheckStage.Rerunning ? f.Proofs : null;
        // DLV-095 stops at the first failed command: what never ran after it is "not run", never "waiting".
        var stopped = saved is { Count: > 0 } ? saved.Any(p => p.ExitCode != 0 || p.TimedOut)
            : live.Entries.Values.Any(v => v == RowState.Failed);
        return facts.Planned.Select(t =>
        {
            var states = t.Proof.Select(cmd =>
            {
                var index = IndexOf(facts.Proof, cmd);
                if (saved is { Count: > 0 })
                    return index < 0 || index >= saved.Count ? RowState.NotRun
                        : saved[index].ExitCode == 0 && !saved[index].TimedOut ? RowState.Passed : RowState.Failed;
                return live.State(index) is RowState.Pending && stopped ? RowState.NotRun : live.State(index);
            }).ToList();
            var state = states.Count == 0 ? RowState.Passed
                : states.Contains(RowState.Failed) ? RowState.Failed
                : states.All(s => s == RowState.Passed) ? RowState.Passed
                : states.Contains(RowState.Running) ? RowState.Running
                : states.Contains(RowState.NotRun) ? RowState.NotRun
                : states.Contains(RowState.Passed) ? RowState.Running : RowState.Pending;
            var word = FinishText.RowWord(state);
            return new RerunRow(t.Title, state, $"{t.Title}: {word}");
        }).ToList();
    }

    private static int IndexOf(IReadOnlyList<string> list, string item)
    {
        for (var i = 0; i < list.Count; i++)
            if (string.Equals(list[i], item, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private static string? FailedTask(FinishFacts facts, FinalVerificationState final)
    {
        var index = final.Proofs.Select((p, i) => (p, i)).Where(x => x.p.ExitCode != 0 || x.p.TimedOut).Select(x => x.i).DefaultIfEmpty(-1).First();
        return index >= 0 && index < facts.Proof.Count ? facts.Planned.FirstOrDefault(t => t.Proof.Contains(facts.Proof[index], StringComparer.Ordinal))?.Title : null;
    }

    private static string Header(FinishFacts facts)
    {
        var tip = facts.Handoff?.Tip;
        var proofs = facts.Final?.Proofs ?? [];
        var passed = proofs.Count(p => p.ExitCode == 0 && !p.TimedOut);
        return tip is null || proofs.Count == 0 ? string.Empty
            : FinishText.RerunOn(Core.Git.Worktrees.WorktreeLayout.IntegrationBranch(facts.SpecId), tip, passed, proofs.Count);
    }

    /// <summary>Frame 7's table behind details: the task ids, the command, exit code and time of each rerun command.</summary>
    private static List<ProofRow> ProofRows(FinishFacts facts) =>
        (facts.Final?.Proofs ?? []).Select((p, i) =>
        {
            var tasks = i < facts.Proof.Count
                ? string.Join(", ", facts.Planned.Where(t => t.Proof.Contains(facts.Proof[i], StringComparer.Ordinal)).Select(t => t.TaskId)) : string.Empty;
            return new ProofRow(tasks, p.Command, FinishText.Exit(p.ExitCode, p.TimedOut), FinishText.Seconds(p.DurationMs), p.ExitCode != 0 || p.TimedOut);
        }).ToList();

    private static FixPanel? Fix(FinishFacts facts)
    {
        if (facts.Final is not { Fix: { } fix } final || final.Status is not (FinalVerificationStatus.FixProposed or FinalVerificationStatus.FixConfirmed))
            return null;
        var waiting = final.Status == FinalVerificationStatus.FixProposed;
        var automatic = final.ConfirmedBy == FinalFixConfirmedBy.Mode;
        var task = facts.FixTask;
        // F-01: a fix for a failed test names the test's task, never the raw command as a goal.
        var testFailed = FinalJudgement.Unjudged(facts);
        var goals = fix.Criteria.Select(c => c.IndexOf(": ", StringComparison.Ordinal) is var i and > 0 && i < 6 ? c[(i + 2)..] : c);
        var doneWhen = testFailed ? FinishText.DoneWhenTestsPass(FailedTask(facts, final)) : FinishText.DoneWhen(LowerFirst(string.Join("; ", goals)));
        var count = Math.Max(1, fix.Criteria.Count);
        var (title, body) = waiting ? (testFailed ? FinishText.FixWaitsTestFailed : FinishText.FixWaits(count), testFailed ? FinishText.FixWaitsTestBody : FinishText.FixWaitsBody)
            : automatic ? (FinishText.FixingByItself, FinishText.FixingByItselfBody(count, testFailed))
            : (FinishText.FixingAfterYou, FinishText.FixingAfterYouBody(count, testFailed));
        return new FixPanel(title, body, waiting ? FinishText.WaitsForYou : FinishText.FixStatus(FinishText.StatusWord(task?.Status), Math.Max(1, task?.Tries ?? 1)),
            FinishText.FixTaskTitle, doneWhen, waiting, automatic, FinishText.FixCardDetail(fix.Id, fix.Tier.ToString()), FinishText.FixScope(fix.Scope),
            FinishText.FixProof(facts.Planned.Count), waiting ? string.Empty : automatic ? FinishText.ConfirmedAutomatically : FinishText.ConfirmedByYou,
            waiting ? string.Empty : FinishText.ConfirmedLine(automatic), fix.Id);
    }

    private static string LowerFirst(string s) => s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
}
