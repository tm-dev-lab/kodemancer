using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// The effectful side of M2-12: reads the <see cref="GitView"/>, applies a <see cref="ReconcilePlan"/> through the existing
/// services (state store, worktree removal, leftovers commit, orphan sweep) and clears stale Git locks after a takeover.
/// Runs under the spec's run lock, before the runner loop. Cleanup problems are warnings (DLV-027); results, never exceptions.
/// </summary>
internal static class ReconcileStep
{
    /// <summary>
    /// Takes the spec's run lock. When it replaced a dead holder's lock, that holder's Git <c>*.lock</c> files are cleared
    /// with the takeover proof (M2-03). If clearing fails, the lock is left in place on purpose (not released): once this
    /// process exits it is stale again, so the next run gets a new proof instead of losing it.
    /// </summary>
    public static Result<RunLock, DeliveryError> Lock(RunnerParts parts, string specId, List<DeliveryWarning> warnings) =>
        Lock(parts.Main, parts.Layout, parts.Paths.LockFile(specId), parts.Options.Probe, parts.Options.CrashPoint, warnings);

    /// <summary>The same lock from its parts, for a caller outside the runner (M2-15 <c>setup-done</c>).</summary>
    public static Result<RunLock, DeliveryError> Lock(GitRepository main, WorktreeLayout layout, string lockFile, IProcessProbe probe,
        Action<string>? crashPoint, List<DeliveryWarning> warnings)
    {
        // M2-29: the project lock first (held for the run, released with the spec lock), so a refusal never drops a takeover proof.
        var stateDir = Path.GetDirectoryName(Path.GetFullPath(lockFile))!;
        var gate = ProjectGate.Enter(new DeliveryPaths(Path.GetDirectoryName(Path.GetDirectoryName(stateDir))!), Path.GetFileNameWithoutExtension(lockFile), probe);
        if (!gate.TryGetValue(out var projectLock))
            return gate.Error;
        var locked = RunLock.Acquire(lockFile, probe);
        if (!locked.TryGetValue(out var runLock))
        {
            projectLock.Dispose();
            return locked;
        }
        runLock.Companion = projectLock;
        if (runLock.Takeover is not { } proof)
            return locked;
        var cleared = WorktreeSweep.ClearStaleLocks(main, layout, proof);
        if (!cleared.TryGetValue(out var files))
            return new DeliveryError(cleared.Error.Code, "stale Git locks of the dead run could not be cleared: " + cleared.Error);
        if (files.Count > 0)
            warnings.Add(new DeliveryWarning(ReconcileCodes.StaleLocksCleared, string.Join(", ", files)));
        try
        {
            crashPoint?.Invoke(ReconcileCrashPoints.AfterLocksCleared);
        }
        catch
        {
            runLock.Dispose(); // a simulated kill in-process: a real one leaves the lock stale instead
            throw;
        }
        return runLock;
    }

    /// <summary>Plans from the view and applies; a report stops the run (a state write or a Git read failed).</summary>
    public static RunReport? Run(RunnerParts parts, RunState state, IReadOnlyList<RunTask> tasks, IReadOnlyList<string> order,
        List<DeliveryWarning> warnings)
    {
        var view = Read(parts, state.SpecId, order);
        if (!view.TryGetValue(out var git))
            return new RunReport(RunEnd.Stopped, view.Error.Code, null, view.Error.Detail);
        var plan = Reconciler.Plan(state.State.Tasks, tasks.ToDictionary(t => t.Task.Id, t => t.Task.Tier, StringComparer.Ordinal), git);
        warnings.AddRange(plan.Flags);
        // INT-01: a stored final verdict judged a tip that reopened work will change; it is dropped before the reopen is
        // written (DLV-004), so a crash in between cannot keep it. A confirmed fix already in the state still runs.
        if (plan.Actions.Any(a => a.Kind == ReconcileKind.Reopen) && state.ResetFinal(FinalAfterReopen(state.State)) is { } notReset)
            return new RunReport(RunEnd.Stopped, notReset.Code, null, notReset.Detail);
        foreach (var action in plan.Actions)
        {
            if (Apply(parts, state, action, warnings) is { } failed)
                return new RunReport(RunEnd.Stopped, failed.Code, action.TaskId, failed.Detail);
            parts.Options.CrashPoint?.Invoke(ReconcileCrashPoints.AfterAction);
        }
        // M2-03: asked again right before the sweep, so a run started meanwhile is seen (a check-then-sweep window remains).
        if (plan.SweepAllowed && OtherRunLive(parts, state.SpecId) is { IsSuccess: true, Value: false })
            Sweep(parts, warnings);
        return null;
    }

    private static DeliveryError? Apply(RunnerParts parts, RunState state, ReconcileAction action, List<DeliveryWarning> warnings)
    {
        if (action.Next is { } next && !Equals(state.Task(action.TaskId), next) && state.Save(next) is { } notSaved)
            return notSaved;
        if (action.Kind == ReconcileKind.Cleanup
            && TaskWorktrees.Remove(parts.Main, parts.Layout, state.SpecId, action.TaskId, parts.Options.CrashPoint) is { IsSuccess: false } removal)
            warnings.Add(new DeliveryWarning(removal.Error.Code, removal.Error.ToString()));
        if (action.Kind == ReconcileKind.CommitWip)
        {
            // The executor's own leftovers commit after its next session is the fallback if this one fails (DLV-022).
            var branch = WorktreeLayout.TaskBranch(state.SpecId, action.TaskId);
            var wip = GitCommit.CommitLeftovers(parts.Layout.TaskPath(state.SpecId, action.TaskId), "refs/heads/" + branch,
                $"chore({state.SpecId}): {action.TaskId} - {ExecutorSession.LeftoverText} (wip after a stopped run)", parts.Identity, parts.Options.Clock());
            if (!wip.IsSuccess)
                warnings.Add(new DeliveryWarning(ReconcileCodes.WipNotCommitted, wip.Error.ToString()));
        }
        return null;
    }

    /// <summary>
    /// M3-29: at the end of a Completed run, one idempotent pass dropping the branch of every DONE task whose tip is still its
    /// reviewed commit, so a cleanup that failed earlier (a warning, DLV-027) does not leave the branch for good. A kept branch
    /// is reported as <see cref="ReconcileCodes.BranchKept"/>.
    /// </summary>
    internal static void DropDoneBranches(RunnerParts parts, RunState state, List<DeliveryWarning> warnings)
    {
        foreach (var task in state.State.Tasks.Where(t => t.Status == DeliveryTaskStatus.Done && t.ReviewedSha is not null))
        {
            var dropped = TaskWorktrees.DropIntegratedBranch(parts.Main, state.SpecId, task.TaskId, task.ReviewedSha!);
            if (!dropped.IsSuccess)
                warnings.Add(new DeliveryWarning(dropped.Error.Code, dropped.Error.ToString()));
            else if (!dropped.Value) // RCN-01: never silent; the branch holds commits past the integrated work, or a worktree uses it
                warnings.Add(new DeliveryWarning(ReconcileCodes.BranchKept,
                    $"{task.TaskId} is done but its branch is kept: its tip is not the reviewed commit, or a worktree has it checked out"));
        }
    }

    /// <summary>Null (verify again from scratch), or FixConfirmed when the fix task is in the state (deliver it, then verify once more).</summary>
    internal static FinalVerificationState? FinalAfterReopen(SpecState spec) =>
        spec.Final is { Fix: { } fix } final && spec.Tasks.Any(t => t.TaskId == fix.Id)
            ? final with { Status = FinalVerificationStatus.FixConfirmed }
            : null;

    /// <summary>DLV-026/027: only marked orphans are deleted; kept and failed folders are reported, never cleaned here.</summary>
    private static void Sweep(RunnerParts parts, List<DeliveryWarning> warnings)
    {
        var swept = WorktreeSweep.Run(parts.Main, parts.Layout);
        if (!swept.TryGetValue(out var report))
        {
            warnings.Add(new DeliveryWarning(ReconcileCodes.OrphanCleanupFailed, swept.Error.ToString()));
            return;
        }
        warnings.AddRange(report.Kept.Select(k => new DeliveryWarning(ReconcileCodes.OrphanKept, k)));
        warnings.AddRange(report.Failed.Select(f => new DeliveryWarning(ReconcileCodes.OrphanCleanupFailed, f)));
        parts.Options.CrashPoint?.Invoke(ReconcileCrashPoints.AfterSweep);
    }

    /// <summary>The Git view: base tip, per task (in order) commit, branch tip and worktree, and whether another spec's run lives.</summary>
    internal static Result<GitView, DeliveryError> Read(RunnerParts parts, string specId, IReadOnlyList<string> order)
    {
        try
        {
            return ReadView(parts, specId, order);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, "the Git view could not be read: " + ex.Message);
        }
    }

    private static Result<GitView, DeliveryError> ReadView(RunnerParts parts, string specId, IReadOnlyList<string> order)
    {
        var main = parts.Main;
        var baseRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(specId);
        var baseTip = GitRefs.Tip(main, baseRef);
        if (!baseTip.TryGetValue(out var tip))
            return Error(baseTip.Error);
        var tasks = new List<TaskGitView>();
        foreach (var id in order)
        {
            var branchRef = "refs/heads/" + WorktreeLayout.TaskBranch(specId, id);
            var commit = tip is null ? Result.Ok<string?, GitError>(null) : GitHistory.FindIntegrationCommit(main, baseRef, specId, id);
            var branch = GitRefs.Tip(main, branchRef);
            if (!commit.IsSuccess || !branch.IsSuccess)
                return Error(commit.IsSuccess ? branch.Error : commit.Error);
            tasks.Add(new TaskGitView(id, commit.Value, branch.Value, Worktree(parts, specId, id, branchRef)));
        }
        var others = OtherRunLive(parts, specId);
        return others.TryGetValue(out var live) ? new GitView(tip, tasks, live) : others.Error;
    }

    /// <summary>Whether another spec's run lock is live (read-only, M2-03); an unreadable state folder is an error, never "no".</summary>
    private static Result<bool, DeliveryError> OtherRunLive(RunnerParts parts, string specId)
    {
        try
        {
            var own = Path.GetFullPath(parts.Paths.LockFile(specId));
            var others = Directory.Exists(parts.Paths.StateDir)
                ? Directory.EnumerateFiles(parts.Paths.StateDir, "*.lock").Where(f => !string.Equals(Path.GetFullPath(f), own, GitNames.PathComparison))
                : [];
            return others.Any(f => RunLock.IsLive(f, parts.Options.Probe));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, "the run locks could not be listed: " + ex.Message);
        }
    }

    private static WorktreeView Worktree(RunnerParts parts, string specId, string taskId, string branchRef)
    {
        var path = parts.Layout.TaskPath(specId, taskId);
        if (!TaskWorktrees.Exists(path))
            return WorktreeView.Absent;
        // M2-14: a marked folder is our own unfinished create (a kill inside the checkout leaves files missing) or removal:
        // debris, never work. Its status must not become a WIP commit, which would commit the missing files as deleted.
        if (File.Exists(WorktreeLayout.RemovalMarker(path)))
            return WorktreeView.Removing;
        var admin = WorktreeAdmin.Dir(parts.Main, WorktreeLayout.AdminName(specId, taskId));
        if (Directory.Exists(admin) && WorktreeAdmin.IsRegistered(admin, path, branchRef))
            return TaskWorktrees.Dirt(path) switch
            {
                null => WorktreeView.Clean,
                { Code: WorktreeCodes.Dirty } => WorktreeView.Dirty,
                _ => WorktreeView.Unreadable,
            };
        return WorktreeView.Unregistered;
    }

    private static DeliveryError Error(GitError error) => new(error.Code, error.ToString());
}
