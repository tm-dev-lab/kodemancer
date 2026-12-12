using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-36 (owner, 2026-12-11, "the app resolves it itself"): what the run settles without the person before it asks. Weakened
/// checks are always rejected and redone, in every mode. A stuck task gets one automatic retry before the person is asked, on a
/// stronger model where the configuration has one: in Autonomous mode the planner rewrites it first (M3-24 (3)); in Guided mode
/// the task the person approved is kept as it is and only tried again with the findings. The retry is durable
/// (<see cref="TaskState.AutoRetried"/>, saved before anything is spent), so a refused or failed one is never paid for again by
/// the next run; the person's own answer (<see cref="Runner.Unblock"/>) clears it. M3-37: Supervised left v1.
/// </summary>
internal sealed partial class TaskRun
{
    /// <summary>The finding id prefix of the automatic weakened-checks rejection.</summary>
    internal const string WeakenedFindingPrefix = "WC-";

    /// <summary>
    /// A Quality block in Guided or Autonomous mode, its one automatic retry not tried yet, the task file still the approved one
    /// (the DLV-005 check is skipped for a BLOCKED task, M3-24 F-01) and, in Autonomous mode, a rewriter wired and no rewrite in force.
    /// </summary>
    private bool CanRetryAlone =>
        _o.AutoRetry && !Task.AutoRetried
        && string.Equals(Task.ApprovalHash, input.FileHash, StringComparison.OrdinalIgnoreCase)
        && Task is { Status: DTS.Blocked, Block.Class: BlockClass.Quality }
        && (!Autonomous || (_o.Rewriter is not null && ActiveRewrite is null));

    /// <summary>
    /// A stuck task (a Quality block: the last rejection, the same failure twice, stalled reviews or sessions) gets exactly one
    /// more attempt before the person is asked. An environmental block, a second block after the retry, a rewrite that fails or
    /// is refused: the task stays BLOCKED and the person is asked (Try again with a note). A spending limit already reached parks
    /// the task on the limit first (resumed BLOCKED, so the retry still comes once the limit is raised); retries spend real money.
    /// </summary>
    private async Task<RunReport?> BlockedAsync()
    {
        var t = Task;
        var block = t.Block;
        if (!CanRetryAlone || block is null)
            return Report(RunEnd.Blocked, block?.Code ?? "blocked", block?.Detail ?? "");
        if (OverBudget(DTS.Blocked, out _) is { } parked)
            return parked;
        // Durable before anything is spent: a kill, a refusal or a failed rewrite never pays for a second automatic retry.
        if (Save(t with { AutoRetried = true }) is { } notMarked)
            return notMarked;
        Crash(RunnerCrashPoints.AfterAutoRetryMarked);
        t = Task;
        TaskRewrite? rewrite = null;
        AloneDecision? decision = null;
        if (Autonomous && _o.Rewriter is { } rewriter)
        {
            var request = new RewriteRequest(parts.Main.WorkingDirectory!, state.SpecId, input.Task, t.Findings, block, t.LastFailureTail)
            {
                SpendAppended = Spent,
                EnvironmentFacts = RewriteRequest.FactsOf(t), // M3-22a (4): denials and the setup result are facts, not code defects
            };
            var rewritten = await rewriter.RewriteAsync(request, ct).ConfigureAwait(false);
            var checkedRewrite = rewritten.TryGetValue(out rewrite) ? rewrite.Check(input.Task) : rewritten.Error;
            if (checkedRewrite is { } refused)
            {
                warnings.Add(new DeliveryWarning(refused.Code, $"{input.Task.Id} was not rewritten: {refused.Detail}"));
                RewriteRefused(refused, request.EnvironmentFacts); // M3-22b
                return Report(RunEnd.Blocked, block.Code, block.Detail);
            }
            decision = AloneDecision.Of(DecisionKind.TaskRewritten, block.Code, _o.Clock(),
                [$"objective: {rewrite!.Objective}", .. rewrite.Criteria.Skip(input.Task.Criteria.Count).Select(c => "added criterion: " + c),
                    .. rewrite.Scope.Except(input.Task.Scope, StringComparer.Ordinal).Select(s => "scope added: " + s),
                    $"tier: {TaskDocument.TierCode(rewrite.Tier)}"]);
        }
        // DLV-075 like a reopen (branch, findings and history kept), but only one more rejection is allowed (DLV-070).
        var reopened = Runner.Unblock.Apply(t, input.Task.Tier, "retry", null);
        if (!reopened.TryGetValue(out var next))
            return Report(RunEnd.Blocked, block.Code, block.Detail);
        var last = Runner.Unblock.LastTier(t, input.Task.Tier);
        next = next with
        {
            AutoRetried = true, // the reopen clears it for the person's answers; this one is the app's
            Rewrite = rewrite is null ? null : rewrite with { FromHash = t.ApprovalHash }, // M3-24 F-01: bound to the approval it was made from
            Attempts = Math.Max(0, _o.MaxAttempts - 1),
            TierFloor = StrongerTier(last, rewrite?.Tier),
            DecidedAlone = decision is null ? t.DecidedAlone : [.. t.DecidedAlone, decision],
        };
        return Save(next); // null: the loop goes on with the new attempt
    }

    /// <summary>
    /// M3-36: the lowest tier of the retry: the first tier above the last attempt's whose model is another one (a stronger model
    /// where one is configured), else the last tier; never below a rewrite's own tier.
    /// </summary>
    private TaskTier StrongerTier(TaskTier last, TaskTier? rewritten)
    {
        var current = parts.Executor.ModelFor(last);
        var floor = last;
        for (var tier = last + 1; tier <= TaskTier.Complex; tier++)
        {
            var model = parts.Executor.ModelFor(tier);
            if (!string.IsNullOrWhiteSpace(model) && !string.Equals(model, current, StringComparison.Ordinal))
            {
                floor = tier;
                break;
            }
        }
        return rewritten is { } r && r > floor ? r : floor;
    }

    /// <summary>
    /// M3-36: work that removes or weakens checks becomes a rejection with a finding the next review must close, so nothing weakened
    /// is ever integrated, in any mode. Autonomous mode also records the decision it took alone (M3-24 (5)); Guided needs no record,
    /// since the finding is what the person sees.
    /// </summary>
    private RunReport? RejectWeakened(TaskState t, ReviewOutcome outcome)
    {
        var finding = WeakenedFinding(outcome.UpdatedFindings);
        var decision = Autonomous ? AloneDecision.Of(DecisionKind.WeakenedChecksRejected, AutonomyCodes.WeakenedChecks, _o.Clock(), [finding.Id]) : null;
        return Reject(t, outcome with { UpdatedFindings = [.. outcome.UpdatedFindings, finding] }, decision);
    }

    internal static Finding WeakenedFinding(IReadOnlyList<Finding> findings) =>
        new(NextId(findings, WeakenedFindingPrefix), FindingSeverity.High, "existing tests and checks",
            "The reviewer says the work removes or weakens existing tests or checks; such work is always rejected and redone.",
            "Every existing test and check kept at least as strict as before.",
            "Redo the work without removing or weakening any test or check; make the code meet them instead.", FindingStatus.Open);

    /// <summary>
    /// A task that waits for the person. M3-36: one parked on weakened checks by an earlier version (which asked the person to
    /// accept it) is redone now, as a rejection would be: reopened with the finding, never integrated as it was; null then, so the
    /// loop goes on with the new attempt. M3-37: one parked by Supervised (which left v1) on the person's acceptance is accepted, as
    /// Guided would have integrated it (tested and approved); null then, so the loop integrates it.
    /// </summary>
    private RunReport? Waiting()
    {
        var t = Task;
        if (t is { Status: DTS.NeedsYou, ResumeStatus: DTS.Approved, NeedsYou: [.., { Kind: NeedsYouKind.Acceptance }] })
        {
            if (EditedAfterApproval() is { } edited) // DLV-005 (M3-37 F-01): never integrated past an edited task file
                return edited(DTS.Approved, t);
            // M3-37: nobody accepted it, so AcceptedSha stays as it was (the Review page reads the work as added by itself)
            var accepted = Runner.Unblock.Apply(t, input.Task.Tier, "accept", null, _o.Clock());
            return accepted.TryGetValue(out var resumed) ? Save(resumed with { AcceptedSha = t.AcceptedSha }) : Stop(accepted.Error.Code, accepted.Error.Detail);
        }
        if (t is not { Status: DTS.NeedsYou, NeedsYou: [.., { Kind: NeedsYouKind.WeakenedChecks }] })
            return StillWaiting();
        if (EditedAfterApproval() is { } changed) // DLV-005 (M3-37 F-01): the redo waits for the edited file's approval
            return changed(DTS.ChangesRequested, t with { Findings = [.. t.Findings, WeakenedFinding(t.Findings)] });
        var reopened = Runner.Unblock.Apply(t, input.Task.Tier, "retry", null);
        if (!reopened.TryGetValue(out var next))
            return Stop(reopened.Error.Code, reopened.Error.Detail);
        return Save(next with { Findings = [.. t.Findings, WeakenedFinding(t.Findings)] });
    }

    /// <summary>DLV-005: a task file edited after approval (or never approved) parks the task as an external edit, as RunAsync does.</summary>
    private Func<DTS, TaskState, RunReport>? EditedAfterApproval() =>
        string.Equals(Task.ApprovalHash, input.FileHash, StringComparison.OrdinalIgnoreCase)
            ? null
            : (resume, from) => Park(NeedsYouKind.ExternalEdit, DeliveryCodes.ExternalEdit, from.ApprovalHash is null
                ? "the task file has no approval hash; approve the plan" : "the task file changed after approval; approve it again", resume, from);
}
