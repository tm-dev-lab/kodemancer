using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>The panel's tone: the check runs (accent edge), passed (success edge and seal), found a gap (info), held or not run (warning).</summary>
public enum FinalPanelTone
{
    Running,
    Met,
    Gap,
    Held,
}

/// <summary>M3-22h: the lane's running line belongs to the final check: none, a spinner (it runs), or the check (it passed).</summary>
public enum FinalLine
{
    None,
    Running,
    Met,
}

/// <summary>A step's or a proof's mark: waiting ring, spinner, done check, or failed cross.</summary>
public enum StepMark
{
    Waiting,
    Running,
    Done,
    Failed,
}

/// <summary>One proof of "Running the full proofs", by the name its card shows ("The cart test").</summary>
public sealed record FinalProofRow(string Name, StepMark Mark, string AutomationName);

/// <summary>One step of "What it is doing": its title, one muted line, its mark and, for the proofs, the proof rows.</summary>
public sealed record FinalStepRow(string Title, string Line, StepMark Mark, string AutomationName, IReadOnlyList<FinalProofRow> Proofs)
{
    public bool HasProofs => Proofs.Count > 0;
}

/// <summary>One goal of "What you asked for", as the plan wrote it, with the line under it.</summary>
public sealed record FinalGoalRow(string Text, string Note, StepMark Mark, string AutomationName);

/// <summary>
/// M3-22h (gap5/BoardFinalCheck, BoardFinalCheckMet): the Board's final-check panel over the six empty columns, as drawn.
/// <see cref="RunningLine"/> replaces the lane's running line ("Final check running: the full proofs"); null when the lane's
/// own line stays (a gap: "Working on: …" the fix).
/// </summary>
public sealed record FinalPanel(string SpecId, FinalPanelTone Tone, string Title, string Lede, string? Clock, string Footer,
    IReadOnlyList<FinalStepRow> Steps, IReadOnlyList<FinalGoalRow> Goals, string? RunningLine)
{
    public bool HasClock => Clock is not null;

    /// <summary>The running line's mark: a spinner while the check runs, the check once it passed.</summary>
    public bool RunningLineMet => Tone == FinalPanelTone.Met;

    /// <summary>
    /// Everything but the clock: the view keeps its rows (and their spinners) while only "Running for m:ss" ticks, and
    /// cross-fades them only when a step, a proof or a goal really changed.
    /// </summary>
    public string Signature => string.Join('|', SpecId, Tone, Title, Lede, Footer, RunningLine,
        string.Join(';', Steps.Select(s => $"{s.Title},{s.Line},{s.Mark},{string.Join(',', s.Proofs.Select(p => p.Name + ":" + p.Mark))}")),
        string.Join(';', Goals.Select(g => $"{g.Text},{g.Note},{g.Mark}")));
}

/// <summary>
/// M3-22h: the final-check panel from the feature's facts and the live progress of the hosted run (<see cref="RerunProgress"/>).
/// Pure: the same facts, progress and time give the same words. With no events seen (a reopen, a run the command line holds),
/// the steps read as waiting, never guessed.
/// </summary>
public static class FinalPanelDisplay
{
    /// <summary>The lane's final-check running line, from the snapshot alone (a Pause or a wait keeps its own line).</summary>
    public static FinalLine LineOf(Board.LaneView lane, RunningTone tone)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (tone != RunningTone.Working)
            return FinalLine.None;
        return lane.FinalCheckRunning ? FinalLine.Running : lane.FinalPassed && lane.Running?.Kind == Board.RunningKind.Running ? FinalLine.Met : FinalLine.None;
    }

    /// <summary>The panel, or null when the lane shows none (the check is not due, not running, or there are no goals).</summary>
    public static FinalPanel? For(FinishFacts facts, RerunProgress live, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(live);
        if (!facts.AtFinalCheck)
            return null;
        var page = FinalCheckDisplay.Page(facts, live);
        var final = facts.Final;
        return page.Stage switch
        {
            FinalCheckStage.Rerunning when facts.Running => Running(facts, page, live, now),
            // Met only while a run is adding it to the project: a project reopened in between has no one adding it (no panel).
            FinalCheckStage.Checked when final?.Status == FinalVerificationStatus.Passed && facts.Handoff is null => facts.Running ? Met(facts, page) : null,
            FinalCheckStage.Checked when page.Fix is not null && facts.FixTask is not { IsDelivered: true } => Ended(facts, page, FinalPanelTone.Gap,
                BoardText.GapTitle, BoardText.GapFooter),
            FinalCheckStage.StillNotMet or FinalCheckStage.Declined when facts.Hold is { } hold => Ended(facts, page, FinalPanelTone.Held,
                BoardText.HeldTitle(FinishText.StillNotMetReason(hold)), string.Empty),
            FinalCheckStage.NotRun => Ended(facts, page, FinalPanelTone.Held, FinishText.CheckNotRun, string.Empty),
            _ => null,
        };
    }

    private static FinalPanel Running(FinishFacts facts, FinalCheckPage page, RerunProgress live, DateTimeOffset now)
    {
        var started = live.StartedAt is not null;
        var retry = live.Attempt > 1;
        var proofs = Proofs(facts, page);
        var passed = proofs.Count(p => p.Mark == StepMark.Done);
        var proofsDone = proofs.Count > 0 && passed == proofs.Count;
        var proofsMoving = proofs.Any(p => p.Mark is StepMark.Running or StepMark.Failed) || (passed > 0 && !proofsDone);

        var copy = live.CopyReady ? StepMark.Done : started ? StepMark.Running : StepMark.Waiting;
        var proofMark = proofs.Any(p => p.Mark == StepMark.Failed) ? StepMark.Failed
            : proofsDone || live.Reviewing || live.Judged ? StepMark.Done
            : proofsMoving || live.CopyReady ? StepMark.Running : StepMark.Waiting;
        var goalsMark = live.Judged ? StepMark.Done : live.Reviewing ? StepMark.Running : StepMark.Waiting;
        var goals = facts.Goals.Count;

        var copyLine = copy == StepMark.Done ? BoardText.CopyReadyLine : retry && copy == StepMark.Running ? BoardText.TryingOnceMore : BoardText.MakingCopy;
        var proofLine = proofMark == StepMark.Done ? BoardText.ProofsPassed(proofs.Count, proofs.Count)
            : retry && proofMark == StepMark.Running ? BoardText.TryingOnceMore : BoardText.ProofsProgress(passed, proofs.Count);
        var goalLine = goalsMark == StepMark.Running ? FinishText.ReviewerChecks : BoardText.GoalsWaiting(goals);
        var steps = new List<FinalStepRow>
        {
            Step(BoardText.PreparingCopy, copyLine, copy, []),
            Step(BoardText.RunningFullProofs, proofLine, proofMark, proofs),
            Step(BoardText.CheckingEachGoal, goalLine, goalsMark, []),
        };
        // The running line names the step under way; with no events seen it says only that the check runs.
        var current = goalsMark == StepMark.Running ? BoardText.StepGoals
            : proofMark == StepMark.Running ? BoardText.StepProofs
            : copy == StepMark.Running ? BoardText.StepCopy
            : null;
        var waiting = facts.Goals.Select(g => new FinalGoalRow(g.Text, BoardText.CheckedAfterProofs, StepMark.Waiting,
            BoardText.WithState(g.Text, BoardText.StepWaiting))).ToList();
        return new FinalPanel(facts.SpecId, FinalPanelTone.Running, BoardText.AllDeliveredCheckRunning, BoardText.FinalCheckLede,
            live.StartedAt is { } at ? BoardText.RunningFor(now - at) : null, BoardText.ThenAdded, steps, waiting, BoardText.FinalRunning(current));
    }

    private static FinalPanel Met(FinishFacts facts, FinalCheckPage page)
    {
        var proofs = Proofs(facts, page);
        var final = facts.Final!;
        var steps = new List<FinalStepRow>
        {
            Step(BoardText.PreparingCopy, BoardText.Ready, StepMark.Done, []),
            Step(BoardText.RunningFullProofs, BoardText.ProofsPassed(proofs.Count, proofs.Count), StepMark.Done, proofs),
            Step(BoardText.CheckingEachGoal, BoardText.GoalsMet(facts.Goals.Count, facts.Goals.Count), StepMark.Done, []),
        };
        var goals = facts.Goals.Select(g => new FinalGoalRow(g.Text, BoardText.SecondAiChecked, StepMark.Done,
            BoardText.WithState(g.Text, FinishText.GoalWord(GoalTone.Met)))).ToList();
        return new FinalPanel(facts.SpecId, FinalPanelTone.Met, BoardText.GoalsMetAdding, BoardText.GoalsMetLede,
            final.StartedAt is { } started ? BoardText.Took(final.At - started) : null, BoardText.ReportOpensSoon, steps, goals, BoardText.GoalsMetLine);
    }

    /// <summary>A gap, a hold or a check that could not run: the shipped words, the goals as judged; the lane's own running line stays.</summary>
    private static FinalPanel Ended(FinishFacts facts, FinalCheckPage page, FinalPanelTone tone, string title, string footer)
    {
        var proofs = Proofs(facts, page);
        var passed = proofs.Count(p => p.Mark == StepMark.Done);
        var notRun = page.Stage == FinalCheckStage.NotRun;
        var met = page.Goals.Count(g => g.Tone == GoalTone.Met);
        var steps = new List<FinalStepRow>
        {
            Step(BoardText.PreparingCopy, notRun ? FinishText.CheckNotRun : BoardText.Ready, notRun ? StepMark.Failed : StepMark.Done, []),
            Step(BoardText.RunningFullProofs, BoardText.ProofsPassed(passed, proofs.Count),
                page.TestsFailed ? StepMark.Failed : notRun ? StepMark.Waiting : StepMark.Done, proofs),
            Step(BoardText.CheckingEachGoal, BoardText.GoalsMet(met, facts.Goals.Count),
                notRun || page.TestsFailed ? StepMark.Waiting : met == facts.Goals.Count ? StepMark.Done : StepMark.Failed, []),
        };
        var goals = page.Goals.Select(g =>
        {
            var mark = g.Tone switch
            {
                GoalTone.Met => StepMark.Done,
                GoalTone.NotChecked => StepMark.Waiting,
                _ => StepMark.Failed,
            };
            var note = g.Tone == GoalTone.Met ? BoardText.SecondAiChecked : g.Note;
            return new FinalGoalRow(g.Text, note, mark, g.AutomationName);
        }).ToList();
        return new FinalPanel(facts.SpecId, tone, title, string.Empty, null, footer, steps, goals, null);
    }

    /// <summary>One row per planned task's proof, named as its card names it, with the rerun's state for that task.</summary>
    private static List<FinalProofRow> Proofs(FinishFacts facts, FinalCheckPage page) =>
        facts.Planned.Select((t, i) =>
        {
            var state = i < page.Rerun.Count ? page.Rerun[i].State : RowState.Pending;
            var mark = state switch
            {
                RowState.Passed => StepMark.Done,
                RowState.Running => StepMark.Running,
                RowState.Failed => StepMark.Failed,
                _ => StepMark.Waiting,
            };
            var name = BoardText.ProofRowName(t.ProofName, t.Proof.Count > 0 ? t.Proof[0] : null, t.Title);
            return new FinalProofRow(name, mark, BoardText.WithState(name, Word(mark)));
        }).ToList();

    private static FinalStepRow Step(string title, string line, StepMark mark, IReadOnlyList<FinalProofRow> proofs) =>
        new(title, line, mark, BoardText.WithState(title, Word(mark)), proofs);

    /// <summary>The mark in words for Narrator: done, in progress, waiting, failed.</summary>
    public static string Word(StepMark mark) => mark switch
    {
        StepMark.Done => BoardText.StepDone,
        StepMark.Running => BoardText.StepInProgress,
        StepMark.Failed => BoardText.StepFailed,
        _ => BoardText.StepWaiting,
    };
}
