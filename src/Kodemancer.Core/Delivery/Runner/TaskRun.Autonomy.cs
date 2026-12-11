using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Git;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-24: what Autonomous mode decides alone inside one task (BLUEPRINT §4.1, the Autonomous paragraph). A decision the runner
/// takes (rewrite, answer, scope accepted, weakened checks) is written in the same save as the transition it causes (DLV-004).
/// A command denied inside the executor session is saved as soon as it is denied (<see cref="DecidedNow"/>, review F-02), so
/// a kill, a crash or a Pause never loses it; the session's end writes the same list again (idempotent).
/// Guided never reaches this file.
/// </summary>
internal sealed partial class TaskRun
{
    private bool Autonomous => _o.Mode == AutonomyMode.Autonomous;

    /// <summary>
    /// Review F-01: the planner's rewrite while it still applies: made from the approval the task still has and the file still
    /// matches. Re-approving an edited task (Hosting clears it too) or a human reopen (<see cref="Runner.Unblock"/>) ends it.
    /// </summary>
    private TaskRewrite? ActiveRewrite => Task.Rewrite is { } r && r.AppliesTo(Task.ApprovalHash, input.FileHash) ? r : null;

    /// <summary>
    /// Review F-02: a command denied alone inside the session is saved at once (the broker calls this one at a time). The
    /// session's end saves the same list from the attempt's start, so nothing is counted twice. A failed save is a warning:
    /// the decision still comes back with the session's outcome.
    /// </summary>
    private void DecidedNow(AloneDecision decision)
    {
        var t = Task;
        if (state.Save(t with { DecidedAlone = [.. t.DecidedAlone, decision] }) is { } notSaved)
            warnings.Add(new DeliveryWarning(notSaved.Code, "a decision taken alone was not saved yet: " + notSaved.Detail));
    }

    /// <summary>
    /// Review F-05: the one Pause for everything (the app's and the CLI's runs alike). Checked where stopping cuts nothing:
    /// before every executor or reviewer session (a task's start, a new attempt, a test-cycle retry, the next session of an
    /// interrupted or answered attempt, a review), never during an integration (DLV-068) nor a session already running (the
    /// app's Pause cancels that one). The run stops with <see cref="AutonomyCodes.Paused"/>; once resumed, the next run goes
    /// on from the persisted state (a stopped review proves the head again). Review F-03: at the same points, an Autonomous run
    /// whose consent was withdrawn (the user switched back to Guided) stops with <see cref="AutonomyCodes.Withdrawn"/>, not
    /// parked, work kept; the next run starts Guided.
    /// </summary>
    private RunReport? StoppedBeforeAttempt()
    {
        if (Task.Status is not (DTS.Todo or DTS.ChangesRequested or DTS.InProgress or DTS.InReview))
            return null;
        if (_o.Paused is { } paused && paused())
            return Report(RunEnd.Stopped, AutonomyCodes.Paused, "the project is paused; resume it to go on");
        if (Autonomous && _o.AutonomyWithdrawn is { } withdrawn && withdrawn())
            return Report(RunEnd.Stopped, AutonomyCodes.Withdrawn, "the user switched back to Guided; the next run is Guided");
        return null;
    }

    /// <summary>
    /// (4) and (2): the agent asked a question or for scope. No one answers in Autonomous mode: the most careful answer is
    /// taken (<see cref="CarefulAnswer"/>), recorded, and a new session of the same attempt gets it as a note. M3-22a: a question
    /// after commands denied in the same session stops the task instead (<see cref="CarefulAnswer.CommandNeeded"/>). Asks in a row are
    /// bounded like interrupted sessions (RPL-022), so an agent that keeps asking ends BLOCKED (then rewritten once).
    /// </summary>
    private RunReport? AnswerAlone(TaskState after, ExecutorResult asked, string code, IReadOnlyList<AloneDecision> sessionDecisions)
    {
        // M3-22a (3): a question after denied commands is the agent blocked on a command it needs: a plain stop, not a question.
        if (CarefulAnswer.CommandNeeded(asked, sessionDecisions) is { } needed)
            return Block(needed, after);
        if (after.Interruptions + 1 >= _o.MaxInterruptions)
            return Block(new(RunnerCodes.Interrupted, BlockClass.Quality, $"{after.Interruptions + 1} sessions in a row ended with a {code} in Autonomous mode"), after);
        var (decision, note) = CarefulAnswer.For(asked, _o.Clock());
        return Save(after with { Interruptions = after.Interruptions + 1, Note = note, DecidedAlone = [.. after.DecidedAlone, decision] });
    }

    /// <summary>(2) The approval accepts the files outside the scope, listed in the same write (weakened checks never get here, M3-36).</summary>
    private RunReport? ApproveAlone(TaskState t, ReviewOutcome outcome, TaskState approved)
    {
        var now = _o.Clock();
        var outside = OutsideScope(t);
        if (outside.Count > 0)
            approved = approved with { DecidedAlone = [.. approved.DecidedAlone, AloneDecision.Of(DecisionKind.ScopeAccepted, AutonomyCodes.ReviewerApproved, now, outside)] };
        if (Save(approved) is { } notSaved)
            return notSaved;
        Crash(RunnerCrashPoints.AfterReviewPersisted);
        return null;
    }

    /// <summary>(2) The files the tested head changes outside the task's scope (Git facts, so changes made by commands count too).</summary>
    private List<string> OutsideScope(TaskState t)
    {
        if (t.BaseSha is not { } baseSha || t.TestedSha is not { } head)
            return [];
        var diff = GitTreeReader.ThreeDotDiff(parts.Main, baseSha, head);
        if (!diff.TryGetValue(out var files))
            return [$"(the changed files could not be listed: {diff.Error.Code})"];
        var gate = new ScopeWriteGate(Doc.Scope, granted: ScopeGrants.Granted(t)); // M3-34: the person's grant is in scope
        return files.SelectMany(f => f.OldPath is { } old ? new[] { f.Path, old } : [f.Path])
            .Where(p => !p.StartsWith(DeliveryPaths.FolderName + "/", StringComparison.OrdinalIgnoreCase) && !gate.InScope(p))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Every spend line of the task (executor, reviewer and the rewriting planner) goes to the live listener; in Autonomous mode, (8) the first time the
    /// feature's spend is seen at or above 80% of its limit a coded warning follows (once per run).
    /// </summary>
    private void Spent(SpendEntry entry)
    {
        parts.Events.Publish(SpendAppended.From(entry));
        if (!Autonomous || _o.SpecBudget?.MaxUsd is not { } limit || limit <= 0 || parts.Watch.Warned)
            return;
        if (!SpendLog.Read(parts.Paths.SpendFile(state.SpecId)).TryGetValue(out var spend) || spend.Spec.Usd < limit * 0.8m)
            return;
        parts.Watch.Warned = true;
        parts.Events.Publish(new SpendLimitWarning(state.SpecId, Doc.Id, spend.Spec.Usd, limit));
    }

    private static string NextId(IReadOnlyList<Finding> findings, string prefix)
    {
        for (var n = 1; ; n++)
        {
            var id = prefix + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (findings.All(f => !string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase)))
                return id;
        }
    }
}

/// <summary>M3-24 (8): whether this run already raised the 80% warning.</summary>
internal sealed class SpendWatch
{
    public bool Warned { get; set; }
}
