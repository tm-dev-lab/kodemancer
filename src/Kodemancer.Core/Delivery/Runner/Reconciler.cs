using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Git.Worktrees;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>What Git says about a task's worktree folder (read once, before planning).</summary>
public enum WorktreeView
{
    Absent,

    /// <summary>Registered and clean.</summary>
    Clean,

    /// <summary>Registered with uncommitted changes (DLV-025).</summary>
    Dirty,

    /// <summary>
    /// Carries the removal marker: a removal that began on a clean worktree, or a create that never finished (M2-14: a kill
    /// inside the checkout leaves files missing). Debris either way, never work to save; registered or not.
    /// </summary>
    Removing,

    /// <summary>A folder Git does not register and nothing proves clean: kept, never deleted (DLV-026).</summary>
    Unregistered,

    /// <summary>Its status could not be read.</summary>
    Unreadable,
}

/// <summary>One task as Git sees it: its integration commit on base (DLV-001), its branch tip and its worktree.</summary>
public sealed record TaskGitView(string TaskId, string? Commit, string? BranchTip, WorktreeView Worktree);

/// <summary>The Git view of a spec. <see cref="BaseTip"/> null: the integration branch is unknown (DLV-082).</summary>
public sealed record GitView(string? BaseTip, IReadOnlyList<TaskGitView> Tasks, bool OtherRunLive);

public enum ReconcileKind
{
    /// <summary>DLV-001: the commit is on base; the status becomes DONE.</summary>
    MarkDone,

    /// <summary>DLV-081: an integrated task's worktree and branch are removed (DLV-027/028).</summary>
    Cleanup,

    /// <summary>DLV-001: DONE without its commit goes back through the gates (APPROVED or IN_REVIEW).</summary>
    Reopen,

    /// <summary>RPL-022: a killed session's leftovers are committed as WIP and the next session gets a progress block.</summary>
    CommitWip,

    /// <summary>Nothing left to resume from; the human decides (Q12 options).</summary>
    Block,
}

/// <summary>A typed corrective action; <see cref="Next"/> is the task state to persist, when the action changes it.</summary>
public sealed record ReconcileAction(ReconcileKind Kind, string TaskId, TaskState? Next = null);

/// <summary>
/// The corrective actions, the informational flags (re-emitted while their condition lasts, DLV-080) and whether the
/// orphan sweep may run (never without a base, DLV-082, nor while another spec's run lives, M2-03).
/// </summary>
public sealed record ReconcilePlan(IReadOnlyList<ReconcileAction> Actions, IReadOnlyList<DeliveryWarning> Flags, bool SweepAllowed);

public static class ReconcileCodes
{
    public const string BaseUnknown = "base_unknown";
    public const string BranchMissing = "task_branch_missing";
    public const string WorktreeKept = "worktree_kept";
    public const string BranchKept = "branch_kept";
    public const string OrphanKept = "orphan_kept";
    public const string OrphanCleanupFailed = "orphan_cleanup_failed";
    public const string WipNotCommitted = "wip_not_committed";
    public const string StaleLocksCleared = "stale_git_locks_cleared";
}

/// <summary>Named crash points of the reconcile step (M2-14 kills at each one).</summary>
public static class ReconcileCrashPoints
{
    public const string AfterLocksCleared = "reconcile_after_locks_cleared";
    public const string AfterAction = "reconcile_after_action";
    public const string AfterSweep = "reconcile_after_sweep";

    public static readonly IReadOnlyList<string> All = [AfterLocksCleared, AfterAction, AfterSweep];
}

/// <summary>
/// M2-12, DLV-080/081: a pure function of (state, Git view) to actions. Deterministic (tasks in the order given) and
/// idempotent: once the actions are applied, planning again yields none. Git wins over the disk (DLV-001).
/// </summary>
public static class Reconciler
{
    /// <summary>The progress block of a session that a kill ended (RPL-022); code-generated, never model text.</summary>
    public const string KilledSessionProgress =
        "The previous session was stopped before it finished; the app committed what it left as a WIP commit on the branch. "
        + "Continue from the branch and do not redo work that is already there.";

    public static ReconcilePlan Plan(IReadOnlyList<TaskState> tasks, IReadOnlyDictionary<string, TaskTier> planned, GitView view)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(planned);
        ArgumentNullException.ThrowIfNull(view);
        var flags = new List<DeliveryWarning>();
        if (view.BaseTip is null)
        {
            // DLV-082: without a base nothing is marked, reopened or cleaned; the runner stops before any write.
            flags.Add(new DeliveryWarning(ReconcileCodes.BaseUnknown, "the integration branch is unknown; reconciliation and the orphan sweep are suspended"));
            return new ReconcilePlan([], flags, SweepAllowed: false);
        }
        var actions = new List<ReconcileAction>();
        foreach (var git in view.Tasks)
        {
            if (tasks.FirstOrDefault(t => t.TaskId == git.TaskId) is not { } task)
                continue;
            if (git.Commit is not null)
                Integrated(task, git, actions, flags);
            else
                NotIntegrated(task, git, planned.GetValueOrDefault(git.TaskId, TaskTier.Normal), actions, flags);
        }
        return new ReconcilePlan(actions, flags, SweepAllowed: !view.OtherRunLive);
    }

    /// <summary>DLV-081: MarkDone, then the worktree and branch are cleaned; a dirty or unverified folder is only flagged (M2-10).</summary>
    private static void Integrated(TaskState task, TaskGitView git, List<ReconcileAction> actions, List<DeliveryWarning> flags)
    {
        if (task.Status != DTS.Done)
            actions.Add(new(ReconcileKind.MarkDone, task.TaskId, task with { Status = DTS.Done, Phase = null, Block = null, ResumeStatus = null }));
        // RCN-01: the branch is deleted only while its tip is the integrated (reviewed) work; commits made after it, or a tip
        // nothing proves integrated (no reviewed SHA), keep branch and worktree. A marked folder is still swept (ref kept).
        var tipIntegrated = git.BranchTip is null || (task.ReviewedSha is not null && git.BranchTip == task.ReviewedSha);
        switch (git.Worktree)
        {
            case WorktreeView.Dirty or WorktreeView.Unregistered or WorktreeView.Unreadable:
                flags.Add(new DeliveryWarning(ReconcileCodes.WorktreeKept,
                    $"{task.TaskId} is integrated but its worktree is {git.Worktree.ToString().ToLowerInvariant()}; it is kept, never cleaned"));
                break;
            case not WorktreeView.Absent when !tipIntegrated:
            case WorktreeView.Absent when !tipIntegrated:
                flags.Add(new DeliveryWarning(ReconcileCodes.BranchKept,
                    $"{task.TaskId} is integrated but its branch has commits that were not ({git.BranchTip![..8]}); branch and worktree are kept"));
                break;
            case WorktreeView.Clean or WorktreeView.Removing:
            case WorktreeView.Absent when git.BranchTip is not null:
                actions.Add(new(ReconcileKind.Cleanup, task.TaskId));
                break;
        }
    }

    private static void NotIntegrated(TaskState task, TaskGitView git, TaskTier tier, List<ReconcileAction> actions, List<DeliveryWarning> flags)
    {
        switch (task.Status)
        {
            // DLV-001: DONE is only a cache. The reviewed work is integrated again only if it is still the branch tip (the
            // integrator reruns the proof on the candidate: no evidence survives the run); newer commits need a review.
            case DTS.Done when git.BranchTip is not null:
                var back = git.BranchTip == task.ReviewedSha ? DTS.Approved : DTS.InReview;
                actions.Add(new(ReconcileKind.Reopen, task.TaskId, task with { Status = back, Phase = TaskPhase.Reviewing, Block = null, ResumeStatus = null }));
                break;
            case DTS.Done:
                actions.Add(Block(task, tier, RunnerCodes.DoneWithoutCommit, "DONE on disk, but base has no integration commit and the task branch is gone"));
                break;
            // A review or an integration of a branch that is gone would recreate it at the base and prove an empty diff.
            case DTS.InReview or DTS.Approved when git.BranchTip is null:
                actions.Add(Block(task, tier, IntegrationCodes.BranchMissing, "the task branch is gone; its reviewed work cannot be found"));
                break;
            // Only a branch that held work (a result, a test or a rejection): a kill right after the attempt started has none yet.
            case DTS.InProgress or DTS.ChangesRequested when git.BranchTip is null && (task.LastResult is not null || task.TestedSha is not null || task.Attempts > 0):
                flags.Add(new DeliveryWarning(ReconcileCodes.BranchMissing, $"{task.TaskId}: the task branch is gone; the next session starts from the base"));
                break;
            // RPL-022: a kill mid-session left changes behind; progress is persisted before the WIP commit (DLV-004).
            case DTS.InProgress when git.Worktree == WorktreeView.Dirty:
                actions.Add(new(ReconcileKind.CommitWip, task.TaskId, task with { Progress = task.Progress ?? KilledSessionProgress }));
                break;
        }
        // INTEGRATING without its commit stays INTEGRATING: the runner's integration rechecks every guard (ch03 q1).
    }

    private static ReconcileAction Block(TaskState task, TaskTier tier, string code, string detail)
    {
        var blocked = task with { Status = DTS.Blocked, ResumeStatus = null, Block = new BlockInfo(code, BlockClass.Environmental, detail) };
        return new(ReconcileKind.Block, task.TaskId, blocked with { Block = blocked.Block! with { Options = Unblock.OptionsFor(blocked, tier) } });
    }
}
