using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// One task through ch03 §1.2, dispatched on the persisted status so a resumed run needs nothing from memory: executor
/// session → proof (test cycles inside the attempt) → review → integration. Each stage returns null to go on, a report
/// to stop the run, or <see cref="Finished"/> once the task is DONE.
/// </summary>
internal sealed partial class TaskRun(RunnerParts parts, RunState state, RunTask input, IReadOnlyList<RunTask> all, List<DeliveryWarning> warnings,
    CancellationToken ct)
{
    public static readonly RunReport Finished = new(RunEnd.Completed, "task_done", null, "");

    private readonly RunnerOptions _o = parts.Options;
    /// <summary>The task as approved, or as the planner rewrote it once in Autonomous mode (M3-24 (3), state only, review F-01).</summary>
    private TaskDocument Doc => ActiveRewrite is { } rewrite ? rewrite.Apply(input.Task) : input.Task;
    private TaskWorktree? _worktree;
    private ProofEvidence? _evidence; // memory only: a resumed review reruns the proof (DLV-031 binds it to HEAD)
    private IReadOnlyList<string> _gaps = [];

    private TaskState Task => state.Task(input.Task.Id);

    private string TaskRef => "refs/heads/" + WorktreeLayout.TaskBranch(state.SpecId, Doc.Id);

    public async Task<RunReport> RunAsync()
    {
        // DLV-005: a task file (M3-22k: or a skill it uses) edited after approval, or never approved (fail closed), waits for approval.
        if (Task.Status is not (DTS.NeedsYou or DTS.Blocked) && ApprovalDrift() is { } drift)
            return Park(NeedsYouKind.ExternalEdit, DeliveryCodes.ExternalEdit, drift, Task.Status);
        while (true)
        {
            if (ct.IsCancellationRequested)
                return new RunReport(RunEnd.Cancelled, RunnerCodes.Cancelled, Doc.Id, "cancelled");
            if (StoppedBeforeAttempt() is { } stopped) // M3-24 F-05 and F-03: Pause or Guided, at the safe point before a session
                return stopped;
            var step = Task.Status switch
            {
                DTS.Todo or DTS.ChangesRequested or DTS.InProgress => await ExecuteAsync().ConfigureAwait(false),
                DTS.InReview => await ReviewAsync().ConfigureAwait(false),
                DTS.Approved or DTS.Integrating => await IntegrateAsync().ConfigureAwait(false),
                DTS.Blocked => await BlockedAsync().ConfigureAwait(false),
                DTS.NeedsYou => Waiting(),
                _ => Finished,
            };
            if (step is not null && !(step.End == RunEnd.Blocked && CanRetryAlone)) // M3-36: a stuck task gets its one automatic retry now
                return step;
        }
    }

    private async Task<RunReport?> ExecuteAsync()
    {
        var t = Task;
        if (OverBudget(t.Status, out _) is { } parked) // resumes where it was, so a new attempt still starts (DLV-071)
            return parked;
        if (t.Status != DTS.InProgress)
        {
            // A new attempt: its tier (DLV-071, O2) and model are recorded before the session starts (DLV-004).
            var baseSha = t.BaseSha;
            if (baseSha is null)
            {
                var tip = GitRefs.Tip(parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(state.SpecId));
                if (!tip.TryGetValue(out baseSha) || baseSha is null)
                    return Stop(tip.IsSuccess ? IntegrationCodes.BaseMissing : tip.Error.Code, "the integration branch cannot be read (DLV-082)");
            }
            var tier = TierPolicy.For(Doc.Tier, t.Attempts, _o.Escalation, t.TierFloor);
            var started = t with
            {
                Status = DTS.InProgress,
                Phase = TaskPhase.Executing,
                BaseSha = baseSha,
                AttemptLog = [.. t.AttemptLog, new AttemptRecord(t.AttemptLog.Count + 1, tier, parts.Executor.ModelFor(tier), _o.Clock())
                {
                    Effort = parts.Executor.EffortFor(tier), // M3-22d: "Haiku 5.5 · high effort" on the tries line
                    ModelName = parts.Executor.ModelNameFor(tier),
                }],
                TestCycles = 0,
                RerunUsed = false,
                Interruptions = 0,
                ReviewRetries = 0,
            };
            if (Save(started) is { } notSaved)
                return notSaved;
            Crash(RunnerCrashPoints.AfterAttemptStarted);
        }
        else if (t.Phase != TaskPhase.Executing && Save(t with { Phase = TaskPhase.Executing }) is { } notExecuting)
            return notExecuting; // M3-03: a resumed attempt runs the executor again, whatever phase the kill left
        if (Worktree() is { } noWorktree)
            return noWorktree;
        var (setupStop, setupNote) = await PrepareAsync(beforeProof: false).ConfigureAwait(false); // M3-22a: the app installs, not the agent
        if (setupStop is not null)
            return setupStop;
        t = Task;
        var note = setupNote is null ? t.Note : string.IsNullOrWhiteSpace(t.Note) ? setupNote : t.Note + "\n\n" + setupNote;
        var brief = new BriefInput(Doc, BuilderSkills, t.Findings.Where(f => f.Status == FindingStatus.Open).ToList(), t.LastFailureTail, t.Progress, note)
        {
            Granted = ScopeGrants.Granted(t), // M3-34: the person's grant, from the state (a resumed or reworked attempt keeps it)
            Autonomous = Autonomous, // M3-22a: the brief says plainly which commands run
        };
        var request = new ExecutorRequest(parts.Main.WorkingDirectory!, state.SpecId, _worktree!, t.BaseSha!, brief,
            t.Contested.ToHashSet(StringComparer.Ordinal), _o.TaskBudget, _o.SpecBudget) { SpendAppended = Spent, Autonomous = Autonomous, DecisionTaken = Autonomous ? DecidedNow : null, OnLoop = StepsOf(SessionRole.Builder) };
        BuilderStarted(t.AttemptLog[^1]); // M3-22j: who is working, for every session of the attempt
        var outcome = await parts.Executor.RunAsync(request, t.AttemptLog[^1].Tier, ct).ConfigureAwait(false);
        if (outcome.SpendError is { } spendError)
            warnings.Add(new DeliveryWarning(spendError.Code, "executor spend not recorded: " + spendError.Detail));
        var after = t with { LastResult = outcome.Result ?? t.LastResult, DecidedAlone = [.. t.DecidedAlone, .. outcome.Decisions] };
        switch (outcome.End)
        {
            case ExecutorEnd.Submitted:
                _gaps = outcome.Gaps; // RPL-020: after the two re-asks the result is taken as is; the reviewer sees the gaps
                var contested = outcome.Result!.FindingResponses.Where(f => f.Answer == FindingAnswer.Contested).Select(f => f.Id);
                if (Save(after with { Contested = [.. t.Contested.Union(contested)], Progress = null, Note = null, Interruptions = 0, Phase = TaskPhase.Proving }) is { } notSaved)
                    return notSaved;
                Crash(RunnerCrashPoints.AfterExecutorPersisted);
                return await ProveAsync().ConfigureAwait(false);
            case ExecutorEnd.Interrupted when t.Interruptions + 1 >= _o.MaxInterruptions:
                return Block(new(RunnerCodes.Interrupted, BlockClass.Quality, $"{t.Interruptions + 1} sessions in a row ended without a result ({outcome.Code})"), after);
            case ExecutorEnd.Interrupted:
                // RPL-022: a new session with the progress block, never a review.
                return Save(after with { Interruptions = t.Interruptions + 1, Progress = outcome.Progress ?? t.Progress });
            case ExecutorEnd.NeedsYou when Autonomous && outcome.NeedsYou is NeedsYouKind.Question or NeedsYouKind.NeedsScope && outcome.Result is { } ask:
                return AnswerAlone(after, ask, outcome.Code, outcome.Decisions);
            case ExecutorEnd.NeedsYou:
                var setup = outcome.HostSetup is { } asked ? HostSetupResume.Redacted(asked) : null; // M2-15 review F-03: stored redacted
                return Park(outcome.NeedsYou ?? NeedsYouKind.Question, outcome.Code, setup?.What ?? outcome.Detail ?? outcome.Code, DTS.InProgress,
                    after with { HostSetup = setup }); // Q2: kept for setup-done's verify
            case ExecutorEnd.BudgetExceeded:
                return Park(NeedsYouKind.Budget, BindingCap(), outcome.Detail ?? outcome.Code, DTS.InProgress, after);
            case ExecutorEnd.Cancelled:
                // M3-24 F-02: a Pause cancels the session; what was decided alone in it is kept (decisions only, the attempt resumes).
                return (outcome.Decisions.Count > 0 ? Save(t with { DecidedAlone = after.DecidedAlone }) : null)
                    ?? Report(RunEnd.Cancelled, RunnerCodes.Cancelled, "cancelled during the executor session");
            default:
                return Block(new(outcome.Code, BlockClass.Environmental, outcome.Detail ?? "the executor session failed"), after);
        }
    }

    /// <summary>The proof on the branch tip; the worktree must be clean so the tested tree is the committed one (DLV-022).</summary>
    private async Task<RunReport?> ProveAsync()
    {
        if (Worktree() is { } noWorktree)
            return noWorktree;
        if ((await PrepareAsync(beforeProof: true).ConfigureAwait(false)).Stop is { } setupStop) // M3-22a: a changed manifest installs again
            return setupStop;
        var head = GitRefs.Tip(parts.Main, TaskRef);
        if (!head.TryGetValue(out var sha) || sha is null)
            return Stop(head.IsSuccess ? IntegrationCodes.BranchMissing : head.Error.Code, $"'{TaskRef}' cannot be read");
        if (Dirty() is { } dirty)
            return dirty;
        // M3-03: the Testing column, also when a resumed review proves the HEAD again.
        if (Task.Phase != TaskPhase.Proving && Save(Task with { Phase = TaskPhase.Proving }) is { } notProving)
            return notProving;
        var t = Task;
        var run = await ProofFor(TaskLogCodes.Proof).RunAsync(Doc.Proof, _worktree!.Path, sha, !t.RerunUsed, ProofProgress(Doc.Id), ct).ConfigureAwait(false);
        if (!run.TryGetValue(out var evidence))
            return run.Error.Code == ProofCodes.Cancelled
                ? Report(RunEnd.Cancelled, RunnerCodes.Cancelled, "cancelled during the proof")
                : Block(new(run.Error.Code, BlockClass.Environmental, run.Error.Detail));
        var cycle = t.TestCycles + 1;
        var decision = ProofCyclePolicy.Decide(evidence, cycle, t.LastFailure, _o.MaxTestCycles);
        t = t with { TestCycles = cycle, RerunUsed = t.RerunUsed || evidence.RerunUsed };
        if (decision.Step == ProofNextStep.Review)
        {
            // DLV-022: a proof that left changes behind tested a tree that is not the committed one.
            if (Dirty() is { } dirtied)
                return dirtied;
            _evidence = evidence;
            // DLV-036: a green run disarms the signature kept across the human's choice.
            if (Save(t with { Status = DTS.InReview, Phase = TaskPhase.Reviewing, TestedSha = sha, LastFailure = null, LastFailureTail = null }) is { } notSaved)
                return notSaved;
            Crash(RunnerCrashPoints.AfterProofPersisted);
            return null;
        }
        t = t with { LastFailure = evidence.Failure ?? t.LastFailure, LastFailureTail = evidence.Runs.Count > 0 ? evidence.Runs[^1].Run.OutputTail : t.LastFailureTail };
        // A test cycle stays inside the attempt (DLV-070); DLV-033/035/039 decide when the cycles end.
        return decision.Step == ProofNextStep.RetryExecutor ? Save(t with { Status = DTS.InProgress, Phase = TaskPhase.Executing }) : Block(decision.Block!, t);
    }

    private async Task<RunReport?> ReviewAsync()
    {
        var t = Task;
        var head = GitRefs.Tip(parts.Main, TaskRef);
        if (_evidence is null || !head.IsSuccess || head.Value != t.TestedSha || _evidence.TestedSha != t.TestedSha)
            return await ProveAsync().ConfigureAwait(false);
        if (OverBudget(DTS.InReview, out var remaining) is { } parked)
            return parked;
        var baseTip = GitRefs.Tip(parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(state.SpecId));
        if (!baseTip.TryGetValue(out var tip) || tip is null)
            return Stop(baseTip.IsSuccess ? IntegrationCodes.BaseMissing : baseTip.Error.Code, "the integration branch cannot be read (DLV-082)");
        var tier = t.AttemptLog.Count > 0 ? t.AttemptLog[^1].Tier : Doc.Tier;
        var others = all.Where(o => o.Task.Id != Doc.Id).Select(o => new TaskRef(o.Task.Id, o.Task.Title)).ToList();
        var outside = Autonomous ? OutsideScope(t) : [];
        var request = new ReviewRequest(Doc, others, _worktree!.Path, tip, _evidence, Claims(t, outside), t.Findings, TierPolicy.ModelTier(tier), remaining)
        {
            Skills = ReviewerSkills, OnLoop = StepsOf(SessionRole.Reviewer),
        };
        parts.Events.Publish(new ReviewStarted(state.SpecId, Doc.Id, t.AttemptLog.Count, request.ExecutorTier));
        ReviewerStarted(request.ExecutorTier, t.AttemptLog.Count); // M3-22j
        var review = await parts.Reviewer.RunAsync(request, ct).ConfigureAwait(false);
        RecordSpend(review);
        var step = Decide(t, review);
        // M3-03: every review start gets a coded end, raised once its state is written (a stop wrote nothing).
        if (step is not { End: RunEnd.Stopped })
            parts.Events.Publish(new ReviewVerdictGiven(state.SpecId, Doc.Id, VerdictCode(review),
                Task.Findings.Where(f => f.Status == FindingStatus.Open).Select(f => f.Id).ToList()));
        return step;
    }

    private string VerdictCode(ReviewSessionResult review) =>
        review.Status == ReviewSessionStatus.Reviewed && review.Outcome is not null
            ? review.Approved ? DeliveryEventCodes.Approved : DeliveryEventCodes.ChangesRequested
            : ct.IsCancellationRequested ? RunnerCodes.Cancelled
            : review.Status == ReviewSessionStatus.Unverified ? RunnerCodes.ReviewUnverified
            : review.Errors.Count > 0 ? review.Errors[0].Code : RunnerCodes.ReviewFailed;

    private RunReport? Decide(TaskState t, ReviewSessionResult review)
    {
        if (review.Status == ReviewSessionStatus.Reviewed && review.Outcome is { } outcome)
            return review.Approved ? Approve(t, outcome, review.ReviewerModel) : Reject(t, outcome, null);
        if (ct.IsCancellationRequested)
            return Report(RunEnd.Cancelled, RunnerCodes.Cancelled, "cancelled during the review");
        var code = review.Errors.Count > 0 ? review.Errors[0].Code : RunnerCodes.ReviewFailed;
        var detail = string.Join("; ", review.Errors.Select(e => e.ToString()));
        if (code == ReviewCodes.ReviewBudget) // BLUEPRINT §4.1: a cap parks, never a block nor a retry; continue reviews again
            return Park(NeedsYouKind.Budget, BindingCap(), detail, DTS.InReview);
        if (code is ReviewCodes.EvidenceStale or ReviewCodes.ProofNotPassed)
            _evidence = null; // our own sequencing: prove the current HEAD again (still bounded below)
        else if (code is ReviewCodes.ReviewerUnavailable or ReviewCodes.GitFailed)
            return Block(new(code, BlockClass.Environmental, detail));
        // Unverified (RPL-038) or no valid verdict (RPL-005): reviewed again, bounded; never an attempt (DLV-070).
        if (t.ReviewRetries >= _o.MaxReviewRetries)
            return review.Status == ReviewSessionStatus.Unverified
                ? Block(new(RunnerCodes.ReviewUnverified, BlockClass.Quality, $"criteria {string.Join(", ", review.UnverifiedCriteria)} stayed unverified"))
                : Block(new(RunnerCodes.ReviewFailed, BlockClass.Environmental, detail));
        return Save(t with { ReviewRetries = t.ReviewRetries + 1 });
    }

    /// <summary>DLV-058: the reviewed SHA is the tip; open findings are settled by the contract's registry.</summary>
    private RunReport? Approve(TaskState t, ReviewOutcome outcome, string? model)
    {
        var approved = t with
        {
            Status = DTS.Approved, ReviewedSha = t.TestedSha, RejectedShas = [], Findings = outcome.UpdatedFindings, ReviewerModel = model,
            ReviewRetries = 0,
        };
        // M3-36 (owner, 2026-12-11): work that removes or weakens checks is always rejected and redone, in every mode; nothing
        // weakened is ever integrated and no one is asked to accept it. The rejection and its finding are one write.
        if (outcome.EscalateWeakenedChecks)
            return RejectWeakened(t, outcome);
        if (Autonomous)
            return ApproveAlone(t, outcome, approved);
        if (Save(approved) is { } notSaved)
            return notSaved;
        Crash(RunnerCrashPoints.AfterReviewPersisted);
        return null;
    }

    /// <param name="decided">M3-24 (5): the automatic rejection's record, saved in the same write as the rejection.</param>
    private RunReport? Reject(TaskState t, ReviewOutcome outcome, AloneDecision? decided)
    {
        if (decided is not null)
            t = t with { DecidedAlone = [.. t.DecidedAlone, decided] };
        var head = t.TestedSha!;
        var withFindings = t with { Findings = outcome.UpdatedFindings, ReviewRetries = 0 };
        // DLV-057 before DLV-070: the executor produced nothing new since the last rejection.
        if (t.RejectedShas.Count > 0 && t.RejectedShas[^1] == head)
            return Block(new(RunnerCodes.StalledReview, BlockClass.Quality, $"rejected again on the same HEAD {head[..8]}"), withFindings);
        var rejected = withFindings with { Attempts = t.Attempts + 1, RejectedShas = [.. t.RejectedShas, head] };
        if (rejected.Attempts >= _o.MaxAttempts)
            return Block(new(RunnerCodes.Rejections, BlockClass.Quality, $"rejected {rejected.Attempts} times"), rejected);
        // DLV-004: findings persisted before the next session; the next attempt starts its own cycles and tier.
        var next = rejected with
        {
            Status = DTS.ChangesRequested, Phase = TaskPhase.Executing, TestCycles = 0, LastFailure = null, LastFailureTail = null, RerunUsed = false, Progress = null,
        };
        if (Save(next) is { } notSaved)
            return notSaved;
        Crash(RunnerCrashPoints.AfterReviewPersisted);
        return null;
    }

    public async Task<RunReport?> IntegrateAsync()
    {
        var t = Task;
        var request = new IntegrationRequest
        {
            SpecId = state.SpecId,
            TaskId = Doc.Id,
            Title = Doc.Title,
            Proof = Doc.Proof,
            Setup = Doc.Setup, // M3-22a: the scratch checkout is prepared like the task's workspace
            SetupInputs = Doc.SetupInputs,
            TestedEvidence = _evidence is { } e && e.TestedSha == t.ReviewedSha ? e : null,
            ReceiptPath = $"{DeliveryPaths.FolderName}/specs/{state.SpecId}/receipts/{Doc.Id}.json",
            Saved = state.Observe, // M3-03: the INTEGRATING and DONE writes raise their events as they happen
            BuildReceipt = facts => RunnerReceipt.Build(state.SpecId, Doc, Task, facts, _o.Clock(),
                state.State.Final is { Fix: { } fix } final && fix.Id == Doc.Id ? final.ConfirmedBy : null,
                PriceLog.Read(parts.Paths.PriceFile(state.SpecId))),
        };
        var result = await parts.Integrator.IntegrateAsync(request, ct).ConfigureAwait(false);
        if (state.Load() is { } unreadable) // the integration service wrote the state itself
            return Stop(unreadable.Code, unreadable.Detail);
        if (result.TryGetValue(out var done))
        {
            warnings.AddRange(done.Warnings);
            return Finished;
        }
        var error = result.Error;
        return error.StatusAfter switch
        {
            DTS.Blocked when Task.Block is { } block => Block(block), // adds the Q12 options the service does not write
            DTS.InReview => null, // DLV-066: the branch moved after the review; prove and review again
            // Refusals that the next run would repeat go to the human; moved base, held locks and I/O stop and resume.
            _ when Permanent.Contains(error.Code) => Block(new(error.Code, BlockClass.Environmental, error.Detail)),
            _ => Stop(error.Code, error.Detail),
        };
    }

    private static readonly HashSet<string> Permanent =
    [
        IntegrationCodes.FinalizeDirty, IntegrationCodes.BranchMissing, IntegrationCodes.BaseMissing, IntegrationCodes.InvalidRequest,
        IntegrationCodes.ScratchIdTaken, IntegrationCodes.NotApproved,
    ];

    private RunReport? Dirty()
    {
        if (TaskWorktrees.Dirt(_worktree!.Path) is not { } dirt)
            return null;
        return dirt.Code == WorktreeCodes.Dirty
            ? Block(new(RunnerCodes.WorktreeDirty, BlockClass.Environmental, dirt.ToString()))
            : Stop(dirt.Code, dirt.Detail);
    }

    /// <summary>DLV-001: the commit is on base; the status is only its cache.</summary>
    public RunReport? MarkDone() => Save(Task with { Status = DTS.Done, Phase = null, Block = null, ResumeStatus = null }) ?? Finished;

    private RunReport? Worktree()
    {
        if (_worktree is not null)
            return null;
        var made = TaskWorktrees.CreateOrAttach(parts.Main, parts.Layout, state.SpecId, Doc.Id, Task.BaseSha!, parts.Identity);
        if (!made.TryGetValue(out _worktree))
            return Block(new(made.Error.Code, BlockClass.Environmental, made.Error.ToString()));
        return null;
    }

    private string? Claims(TaskState t, List<string> outside)
    {
        if (t.LastResult is null)
            return null;
        var json = JsonSerializer.Serialize(t.LastResult, DeliveryJson.Options);
        if (_gaps.Count > 0)
            json += "\nGaps found by the app (RPL-020):\n- " + string.Join("\n- ", _gaps);
        json += ScopeGrants.ForReviewer(t); // M3-34
        // M3-24 (2): facts from Git, not claims; approving accepts these files.
        return outside.Count == 0 ? json : json + "\nFiles changed outside the task's scope (found by the app; they are integrated only if you "
            + "approve, so request changes for any the task does not need):\n- " + string.Join("\n- ", outside);
    }

    private RunReport Park(NeedsYouKind kind, string code, string detail, DTS resume, TaskState? from = null)
    {
        var t = from ?? Task;
        var parked = t with { Status = DTS.NeedsYou, ResumeStatus = resume, NeedsYou = [.. t.NeedsYou, new NeedsYouRecord(kind, $"{code}: {detail}", _o.Clock())] };
        return Save(parked) ?? Report(RunEnd.NeedsYou, code, detail) with { Wait = kind };
    }

    /// <summary>
    /// M2-13: a run that finds the task still parked reports the last record's code (Park stores "&lt;code&gt;: &lt;detail&gt;")
    /// and its kind, so the CLI gives the exit code of the wait (review F-01: 10 host setup, 4 budget, else 11).
    /// </summary>
    private RunReport StillWaiting()
    {
        if (Task.NeedsYou is not [.., var last])
            return Report(RunEnd.NeedsYou, "needs_you", "");
        var i = last.Detail.IndexOf(": ", StringComparison.Ordinal);
        return Report(RunEnd.NeedsYou, i > 0 ? last.Detail[..i] : "needs_you", last.Detail) with { Wait = last.Kind };
    }

    /// <summary>DLV-008/009 plus Q12: the block carries its code, class, facts and the code-generated options.</summary>
    private RunReport Block(BlockInfo block, TaskState? from = null)
    {
        var t = (from ?? Task) with { Status = DTS.Blocked, Block = block, ResumeStatus = null };
        t = t with { Block = block with { Options = Unblock.OptionsFor(t, Doc.Tier) } };
        return Save(t) ?? Report(RunEnd.Blocked, block.Code, block.Detail);
    }

    private RunReport? Save(TaskState task) => state.Save(task) is { } e ? Stop(e.Code, e.Detail) : null;

    private RunReport Stop(string code, string detail) => Report(RunEnd.Stopped, code, detail);

    private RunReport Report(RunEnd end, string code, string detail) => new(end, code, Doc.Id, detail);

    private void Crash(string point) => _o.CrashPoint?.Invoke(point);
}
