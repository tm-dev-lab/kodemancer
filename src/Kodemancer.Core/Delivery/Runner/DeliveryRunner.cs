using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M2-11: the delivery state machine (ch03 §1.2 minus model recovery, Q12). One task at a time in topological order
/// (DLV-010); a task runs only when Git has the integration commit of every dependency (DLV-003); the run stops at the
/// first BLOCKED or waiting task, or reports Stalled with the pending ids (DLV-013). The run holds the spec's
/// <see cref="RunLock"/> throughout (M2-10 leaves it to the caller). Every transition is persisted before the action it
/// enables (DLV-004), so a killed run resumes from the state file alone. Results, never exceptions.
/// </summary>
public sealed partial class DeliveryRunner
{
    private readonly RunnerParts _parts;

    public DeliveryRunner(GitRepository main, WorktreeLayout layout, GitIdentity identity, ITaskExecutor executor, ITaskProof proof,
        ITaskReviewer reviewer, ITaskIntegrator integrator, RunnerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
        var o = options ?? new RunnerOptions();
        _parts = new RunnerParts(main, layout, identity, executor, proof, reviewer, integrator, o, paths, new StateStore(paths), new EventGuard(o.Events));
    }

    /// <summary>M3-03: a listener that threw is reported as a coded warning; the run itself went on.</summary>
    private RunReport WithListenerFailures(RunReport report) =>
        _parts.Events.Drain() is { Count: > 0 } failed ? report with { Warnings = [.. report.Warnings, .. failed] } : report;

    /// <param name="spec">The approved spec; its global criteria drive the final verification (M2-18) when the option is on.</param>
    public async Task<RunReport> RunAsync(string specId, IReadOnlyList<RunTask> tasks, CancellationToken ct, SpecDocument? spec = null) =>
        WithListenerFailures(await RunLockedAsync(specId, tasks, spec, ct).ConfigureAwait(false));

    private async Task<RunReport> RunLockedAsync(string specId, IReadOnlyList<RunTask> tasks, SpecDocument? spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (_parts.Main.WorkingDirectory is null)
            return new RunReport(RunEnd.Stopped, RunnerCodes.NoRepository, null, "delivery needs a repository with a working directory");
        var (order, errors) = PlanOrder.Compute(tasks.Select(t => t.Task).ToList());
        if (errors.Count > 0 || !DeliveryIds.IsValid(specId))
            return new RunReport(RunEnd.Stopped, RunnerCodes.PlanInvalid, null, string.Join("; ", errors.Select(e => e.Detail).DefaultIfEmpty("invalid spec id")));
        var warnings = new List<DeliveryWarning>();
        var locked = ReconcileStep.Lock(_parts, specId, warnings);
        if (!locked.TryGetValue(out var runLock))
            return Stopped(locked.Error, null);
        using (runLock)
        {
            // DLV-082: fail closed, before any write, without the integration branch the plan approval created.
            var baseTip = GitRefs.Tip(_parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(specId));
            if (!baseTip.TryGetValue(out var tip) || tip is null)
                return new RunReport(RunEnd.Stopped, baseTip.IsSuccess ? Integration.IntegrationCodes.BaseMissing : baseTip.Error.Code, null,
                    "the integration branch cannot be read; approve the plan first");
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if ((state.Load() ?? state.Prepare(order)) is { } broken)
                return Stopped(broken, null);
            if (state.State.Tasks.Any(t => t.NeedsYou.Any(n => n.Kind == NeedsYouKind.HostSetup)))
                _parts.Options.RefreshHostEnvironment?.Invoke(); // Q2: a fresh process still holds the old environment
            RunReport report;
            // M2-26: at most two passes; the second only after the mode confirmed the single fix task itself.
            for (var autoConfirmed = false; ; autoConfirmed = true)
            {
                // M2-18: a confirmed final-fix task lives only in the state (added on confirmation); it joins the run last.
                if (state.State.Final is { Fix: { } fix } && state.State.Tasks.Any(t => t.TaskId == fix.Id) && tasks.All(t => t.Task.Id != fix.Id))
                {
                    // M3-22k: the fix works on the whole feature, so its sessions get the feature's skills (each role its own).
                    tasks = [.. tasks, new RunTask(fix.ToDocument(), fix.Hash(), [.. tasks.SelectMany(t => t.Skills).DistinctBy(s => s.Name)])];
                    order = [.. order, fix.Id];
                }
                // M2-12: Git wins over the disk before anything runs (DLV-001, DLV-080/081).
                report = ReconcileStep.Run(_parts, state, tasks, order, warnings)
                    ?? await RunTasksAsync(state, order, tasks.ToDictionary(t => t.Task.Id, StringComparer.Ordinal), warnings, ct).ConfigureAwait(false);
                report = report with { Warnings = warnings };
                // M3-39: the person's answer about a file both sides changed goes onto the feature first, then is checked again.
                if (report.End == RunEnd.Completed && !autoConfirmed)
                {
                    report = await ApplySameFileAsync(state, report, ct).ConfigureAwait(false);
                    warnings = [.. report.Warnings];
                }
                if (report.End == RunEnd.Completed && _parts.Options.FinalVerification && spec is { GlobalCriteria.Count: > 0 })
                {
                    // M3-36: the person's branch moved on: brought into the feature first, so the check runs on what will land.
                    if (!autoConfirmed && BaseCatchUp.Run(_parts, state) is { } caughtUp)
                        report = report with { Warnings = warnings = [.. report.Warnings, caughtUp] };
                    report = await new FinalVerification(_parts, state, spec, tasks, order, ct).RunAsync(report).ConfigureAwait(false);
                }
                if (autoConfirmed || report.Code != RunnerCodes.FinalFixProposed)
                    break;
                warnings = [.. report.Warnings];
                if (ApplyFixAnswer(state, "confirm_final_fix", FinalFixConfirmedBy.Mode, _parts.Options.Mode) is { } notConfirmed)
                    return report with { Warnings = [.. warnings, new DeliveryWarning(notConfirmed.Code, notConfirmed.Detail)] };
                _parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.AfterFinalFixAutoConfirmed);
                warnings.Add(new DeliveryWarning(RunnerCodes.FinalFixConfirmedByMode, FinalVerification.ConfirmedText(state.State.Final!)!));
            }
            if (report.End == RunEnd.Completed)
            {
                ReconcileStep.DropDoneBranches(_parts, state, warnings = [.. report.Warnings]);
                report = report with { Warnings = warnings };
            }
            var specStatus = report.End switch
            {
                RunEnd.Completed => SpecStatus.Completed,
                RunEnd.Blocked => SpecStatus.Blocked,
                _ => SpecStatus.InProgress,
            };
            // M3-24 (7): an Autonomous feature with no way out alone waits in Needs you without holding the project's slot.
            var park = _parts.Options.Mode == AutonomyMode.Autonomous && report.End is RunEnd.Blocked or RunEnd.NeedsYou
                ? new FeaturePark(report.Code, report.TaskId, _parts.Options.Clock()) : null;
            if ((state.Load() ?? state.SaveSpec(specStatus, park)) is not { } notSaved)
                return specStatus == SpecStatus.Completed ? Handoff(state, report) : park is null ? report : report with { Parked = park };
            return report.End == RunEnd.Completed
                ? Stopped(notSaved, null)
                : report with { Warnings = [.. report.Warnings, new DeliveryWarning(notSaved.Code, notSaved.Detail)] };
        }
    }

    /// <summary>
    /// M2-19: after COMPLETED is saved, once per integration tip: a later COMPLETED with more work integrated (a confirmed
    /// final fix, a task added by a new approval) decides again (review F-03); a state saved before the tip was recorded
    /// counts as another tip. A crash between the ref move and this save reruns idempotently (the base already at the tip
    /// is <c>delivered</c>). The outcome is informational: the run stays Completed. M3-13: a final check that failed or could not
    /// run holds the work off the base branch (<see cref="HeldHandoff"/>, coded <c>held_not_proven</c>/<c>held_not_checked</c>).
    /// </summary>
    private RunReport Handoff(RunState state, RunReport report)
    {
        var s = state.State;
        var tip = GitRefs.Tip(_parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(s.SpecId)).TryGetValue(out var t) ? t : null;
        // M3-13: a failed or unavailable final check never moves the base branch (HeldHandoff); the saved verdict decides, not the report.
        var held = HeldHandoff.CodeForFeature(s);
        // M3-38: a wait for the name and email is decided again on every run (they may have been saved since).
        // M3-39: a same-file question is decided again on every run too (the person may have changed, undone or answered it since).
        var reuse = s.Handoff is { Tip: { } saved, IsWaitingForIdentity: false, IsSameFile: false } && saved == tip && (s.Handoff.IsHeld ? s.Handoff.Code == held : held is null || s.Handoff.IsDelivered);
        var warnings = report.Warnings.ToList();
        if (!reuse && held is null && _parts.Paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
            warnings.Add(new DeliveryWarning(ignore.Error.Code, ignore.Error.Detail)); // the hand-off then sees the spec copies as in the way
        var handoff = reuse ? s.Handoff!
            : held is { } code ? HeldHandoff.Run(_parts.Main, s.SpecId, s.BaseBranch, s.BaseSha, code, _parts.Options.Clock())
            : MustAskForIdentity ? BaseHandoff.WaitForIdentity(s.SpecId, s.BaseBranch, tip, _parts.Options.Clock())
            : BaseHandoff.Run(_parts.Main, s.SpecId, s.BaseBranch, s.BaseSha, _parts.Identity, _parts.Options.Clock(), SameFileContext(state));
        if (!reuse && state.SaveHandoff(handoff, QuestionAfter(s.SameFile, handoff)) is { } notSaved)
            warnings.Add(new DeliveryWarning(notSaved.Code, notSaved.Detail));
        if (!handoff.IsDelivered)
            warnings.Add(new DeliveryWarning(handoff.Code, handoff.Advice));
        return report with { Warnings = warnings, Handoff = handoff };
    }

    private async Task<RunReport> RunTasksAsync(RunState state, IReadOnlyList<string> order, Dictionary<string, RunTask> tasks,
        List<DeliveryWarning> warnings, CancellationToken ct)
    {
        var integrated = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<string>();
        foreach (var id in order)
        {
            var baseRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(state.SpecId);
            var found = GitHistory.FindIntegrationCommit(_parts.Main, baseRef, state.SpecId, id);
            if (!found.TryGetValue(out var commit))
                return new RunReport(RunEnd.Stopped, found.Error.Code, id, found.Error.Detail) { Warnings = warnings };
            var task = state.Task(id);
            var run = new TaskRun(_parts, state, tasks[id], tasks.Values.ToList(), warnings, ct);
            if (commit is not null)
            {
                // DLV-001: Git decides. APPROVED/INTEGRATING finish through the integration service (cleanup included).
                var finished = task.Status is DeliveryTaskStatus.Approved or DeliveryTaskStatus.Integrating
                    ? await run.IntegrateAsync().ConfigureAwait(false)
                    : task.Status == DeliveryTaskStatus.Done ? null : run.MarkDone();
                if (finished is not null && !ReferenceEquals(finished, TaskRun.Finished))
                    return finished with { Warnings = warnings };
                integrated.Add(id);
                continue;
            }
            if (task.Status == DeliveryTaskStatus.Done || tasks[id].Task.DependsOn.Any(d => !integrated.Contains(d)))
            {
                // DLV-003: DONE on disk without its commit releases nothing (the reconciler reopened it already); dependents wait.
                pending.Add(id);
                continue;
            }
            var report = await run.RunLoggedAsync().ConfigureAwait(false);
            if (!ReferenceEquals(report, TaskRun.Finished))
                return report with { Warnings = warnings };
            integrated.Add(id);
        }
        return pending.Count > 0
            ? new RunReport(RunEnd.Stalled, RunnerCodes.Stalled, null, $"waiting for dependencies without an integration commit: {string.Join(", ", pending)}") { Pending = pending, Warnings = warnings }
            : new RunReport(RunEnd.Completed, RunnerCodes.Completed, null, "every task is integrated") { Warnings = warnings };
    }

    /// <summary>
    /// Q12: applies one code-generated option to a BLOCKED or waiting task (the CLI's <c>unblock</c> and <c>accept</c>, M2-13),
    /// under the run lock, compare-before-write. The next run continues from the new state.
    /// </summary>
    /// <param name="shown">M3-34 review F-01: for <c>allow_files</c>, the paths the person was shown (null: not checked).</param>
    public Result<TaskState, DeliveryError> Unblock(string specId, TaskDocument task, string optionId, string? note, IReadOnlyList<string>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var locked = ReconcileStep.Lock(_parts, specId, []); // a takeover here clears the dead run's Git locks too (M2-03)
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if (state.Load() is { } broken)
                return broken;
            if (state.State.Tasks.All(t => t.TaskId != task.Id))
                return new DeliveryError(RunnerCodes.TaskNotFound, $"spec '{specId}' has no task '{task.Id}' in its state");
            var applied = Runner.Unblock.Apply(state.Task(task.Id), task.Tier, optionId, note, _parts.Options.Clock(), shown);
            if (!applied.TryGetValue(out var updated))
                return applied.Error;
            return state.Save(updated) is { } notSaved ? notSaved : updated;
        }
    }

    /// <summary>The answers to a proposed final-fix task (M2-13 <c>status</c> and <c>unblock</c>).</summary>
    public static IReadOnlyList<UnblockOption> FinalFixOptions => FinalVerification.FixOptions;

    /// <summary>
    /// M2-18: the human's answer to a proposed final-fix task (<see cref="FinalVerification.FixOptions"/>), under the run lock.
    /// Confirming adds the task to the state with its approval hash; the next run delivers it and verifies once more.
    /// </summary>
    public Result<FinalVerificationState, DeliveryError> ConfirmFinalFix(string specId, string optionId)
    {
        var locked = RunLock.Acquire(_parts.Paths.LockFile(specId), _parts.Options.Probe);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if (state.Load() is { } broken)
                return broken;
            return ApplyFixAnswer(state, optionId, FinalFixConfirmedBy.Human) is { } notApplied ? notApplied : state.State.Final!;
        }
    }

    /// <summary>M3-38: the app asks for a name and email first, and Git has neither (or one of them) set.</summary>
    private bool MustAskForIdentity => _parts.Options.IdentityMissing?.Invoke() == true;

    /// <summary>
    /// M3-13 ("Check again"): decides the hand-off of a COMPLETED feature once more, under the run lock, after the person
    /// cleared what stood in the way. The run itself reuses a saved hand-off for the same tip (<see cref="Handoff"/>), so
    /// without this nothing would look again. A delivered hand-off is returned as it is; a feature not completed has none.
    /// </summary>
    public Result<HandoffState, DeliveryError> HandoffAgain(string specId)
    {
        var locked = RunLock.Acquire(_parts.Paths.LockFile(specId), _parts.Options.Probe);
        if (!locked.TryGetValue(out var runLock))
            return locked.Error;
        using (runLock)
        {
            var state = new RunState(_parts.Store, specId, _parts.Events, _parts.TaskLog);
            if (state.Load() is { } broken)
                return broken;
            var s = state.State;
            if (s.Status != SpecStatus.Completed)
                return new DeliveryError(RunnerCodes.NotWaiting, $"{specId} is not completed; nothing is handed off yet");
            if (s.Handoff is { IsDelivered: true } done)
                return done;
            // M3-13: Check again never lands work the final check did not prove; it only says where the held work is.
            if (HeldHandoff.CodeForFeature(s) is { } held)
            {
                var kept = HeldHandoff.Run(_parts.Main, s.SpecId, s.BaseBranch, s.BaseSha, held, _parts.Options.Clock());
                return state.SaveHandoff(kept) is { } keptNotSaved ? keptNotSaved : kept;
            }
            if (MustAskForIdentity)
            {
                var tip = GitRefs.Tip(_parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(s.SpecId)).TryGetValue(out var t) ? t : null;
                var waiting = BaseHandoff.WaitForIdentity(s.SpecId, s.BaseBranch, tip, _parts.Options.Clock());
                return state.SaveHandoff(waiting) is { } waitNotSaved ? waitNotSaved : waiting;
            }
            if (_parts.Paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
                return ignore.Error; // the hand-off would see the spec copies as in the way
            var handoff = BaseHandoff.Run(_parts.Main, s.SpecId, s.BaseBranch, s.BaseSha, _parts.Identity, _parts.Options.Clock(), SameFileContext(state));
            return state.SaveHandoff(handoff, QuestionAfter(s.SameFile, handoff)) is { } notSaved ? notSaved : handoff;
        }
    }

    /// <summary>M2-26: the status and report line for a confirmed fix task (the human or the mode); null otherwise.</summary>
    public static string? FinalFixConfirmedText(FinalVerificationState final) => FinalVerification.ConfirmedText(final);

    /// <summary>Confirms or declines the proposed fix, under the run lock the caller holds.</summary>
    private static DeliveryError? ApplyFixAnswer(RunState state, string optionId, FinalFixConfirmedBy by, AutonomyMode? mode = null)
    {
        var applied = FinalVerification.Confirm(state.State.Final, optionId, by, mode);
        if (!applied.TryGetValue(out var final))
            return applied.Error;
        var fix = final.Fix!;
        var addTask = final.Status == FinalVerificationStatus.FixConfirmed && state.State.Tasks.All(t => t.TaskId != fix.Id);
        // One atomic write: the fix task's state and the confirmation together.
        return state.SaveFinal(final, addTask ? new TaskState { TaskId = fix.Id, ApprovalHash = fix.Hash() } : null);
    }

    private static RunReport Stopped(DeliveryError error, string? taskId) => new(RunEnd.Stopped, error.Code, taskId, error.Detail);
}

/// <summary>What every part of a run shares.</summary>
internal sealed record RunnerParts(GitRepository Main, WorktreeLayout Layout, GitIdentity Identity, ITaskExecutor Executor, ITaskProof Proof,
    ITaskReviewer Reviewer, ITaskIntegrator Integrator, RunnerOptions Options, DeliveryPaths Paths, StateStore Store, EventGuard Events)
{
    /// <summary>M3-24 (8): the run's 80% spending warning, raised once.</summary>
    public SpendWatch Watch { get; } = new();

    /// <summary>M3-22b: the host's task log, guarded (a writer that throws never breaks the run).</summary>
    public TaskLogGuard TaskLog { get; } = new(Options.TaskLog);
}

/// <summary>
/// The spec state as last read or written by this run, with the hash the next save must expect (DLV-005). M3-03: every
/// durable change it sees (its own writes, a reload, the integration service's writes) raises its events (<see cref="StateEvents"/>).
/// </summary>
internal sealed class RunState(StateStore store, string specId, IDeliveryEvents? events = null, TaskLogGuard? log = null)
{
    public string SpecId => specId;

    public SpecState State { get; private set; } = new() { SpecId = specId, Status = SpecStatus.InProgress };

    private string? _hash;

    /// <summary>The last durable state seen, for the event diff; null until the first load or write.</summary>
    private SpecState? _seen;

    public TaskState Task(string id) => State.Tasks.First(t => t.TaskId == id);

    public DeliveryError? Load()
    {
        var loaded = store.Load(specId);
        if (!loaded.TryGetValue(out var snapshot))
            return loaded.Error;
        State = snapshot.State ?? State;
        _hash = snapshot.Hash;
        Observe(snapshot.State);
        return null;
    }

    /// <summary>A durable state written by someone else under this run's lock (the integration service).</summary>
    public void Observe(SpecState? durable)
    {
        if (durable is null)
            return;
        if (events is not null)
            foreach (var e in StateEvents.Diff(_seen, durable))
                events.Publish(e);
        if (log is { Enabled: true }) // M3-22b: the task log's lines from the same diff
            log.Write(TaskLogDiff.Entries(_seen, durable));
        _seen = durable;
    }

    /// <summary>Adds a TODO entry for every task the state does not know yet and marks the spec in progress.</summary>
    public DeliveryError? Prepare(IReadOnlyList<string> order)
    {
        var missing = order.Where(id => State.Tasks.All(t => t.TaskId != id)).Select(id => new TaskState { TaskId = id });
        return Write(State with { Status = SpecStatus.InProgress, Delivering = true, Parked = null, Tasks = [.. State.Tasks, .. missing] });
    }

    public DeliveryError? Save(TaskState task) =>
        Write(State with { Tasks = State.Tasks.Select(t => t.TaskId == task.TaskId ? task : t).ToList() });

    public DeliveryError? SaveFinal(FinalVerificationState final, TaskState? addTask = null) =>
        Write(State with { Final = final, Tasks = addTask is null ? State.Tasks : [.. State.Tasks, addTask] });

    /// <summary>Replaces the stored final verdict (compare-before-write, DLV-005); nothing is written when the status already matches.</summary>
    public DeliveryError? ResetFinal(FinalVerificationState? final) =>
        State.Final?.Status == final?.Status ? null : Write(State with { Final = final });

    public DeliveryError? SaveHandoff(HandoffState handoff) => Write(State with { Handoff = handoff });

    /// <summary>M3-39: the hand-off and the same-file question it leaves, in one write.</summary>
    public DeliveryError? SaveHandoff(HandoffState handoff, SameFileState? sameFile) => Write(State with { Handoff = handoff, SameFile = sameFile });

    /// <summary>M3-33: one whole-state change in a single compare-before-write save (a fix approved: tasks, round, verdict and status together).</summary>
    public DeliveryError? Replace(SpecState next) => Write(next);

    /// <param name="parked">M3-24 (7): the park of an Autonomous run that ended waiting for the human; null otherwise.</param>
    public DeliveryError? SaveSpec(SpecStatus status, FeaturePark? parked = null) =>
        State.Status == status && State.Parked == parked ? null : Write(State with { Status = status, Parked = parked });

    private DeliveryError? Write(SpecState next)
    {
        var saved = store.Save(next, _hash);
        if (!saved.TryGetValue(out var snapshot))
            return saved.Error;
        State = next;
        _hash = snapshot.Hash;
        Observe(next);
        return null;
    }
}
