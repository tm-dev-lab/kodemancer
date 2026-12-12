using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// What <c>approve</c> did, in order: the plan's warnings, the commit on <c>kodemancer/&lt;spec&gt;</c> (null when the
/// state already existed), then either the error or the approval of <see cref="TaskCount"/> tasks.
/// </summary>
public sealed record ApproveResult(string SpecId, IReadOnlyList<PlanIssue> Warnings, ApprovalOutcome? Committed, int TaskCount, HostingError? Error);

/// <summary>M2-13 <c>approve</c> (moved by M3-02): results, never console output.</summary>
public static class ApprovalService
{
    public static ApproveResult Approve(HostContext host, string repo, string specId)
    {
        ArgumentNullException.ThrowIfNull(host);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return Failed(specId, [], null, opened.Error);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var loaded = SpecFolder.Load(paths, specId);
            if (!loaded.TryGetValue(out var folder))
                return Failed(specId, [], null, loaded.Error.ToString());
            var check = PlanCheck.Run(folder.Spec, folder.Tasks, IgnoredPaths.ForRepository(Path.GetDirectoryName(paths.Root)!));
            var problems = folder.Tasks.Problems.Select(p => $"{p.FileName}: {p.Error}").Concat(check.Errors.Select(e => $"{e.Code}: {e.Detail}")).ToList();
            if (problems.Count > 0)
                return Failed(specId, check.Warnings, null, "the plan has errors: " + string.Join("; ", problems));
            // M3-22k: the skill checks' warnings (a reused skill edited outside a plan) are said with the plan's.
            var skillWarnings = SkillPlan.Resolve(paths, specId, folder.Tasks.Tasks, promote: true).Warnings;
            return Commit(main, paths, folder) with { Warnings = [.. check.Warnings, .. skillWarnings] };
        }
    }

    /// <summary>
    /// Commits the plan onto <c>kodemancer/&lt;spec&gt;</c> (M2-05) and writes the approval and each task's hash into the
    /// state (DLV-005). With a state already there (a task revised after <c>unblock --option revise_task</c>), only the hashes
    /// are refreshed and a task parked as <c>external_edit</c> resumes; the branch keeps the first approved copy.
    /// </summary>
    public static ApproveResult Commit(GitRepository main, DeliveryPaths paths, SpecFolder folder)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(folder);
        var spec = folder.SpecId;
        // M2-13 review F-02: the state (and the lock beside it) only ever lands in a git-ignored folder.
        if (paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
            return Failed(spec, [], null, $"{ignore.Error.Code}: {paths.GitIgnore} cannot be written, so no state is saved: {ignore.Error.Detail}");
        using var held = RunLock.Acquire(paths.LockFile(spec), new SystemProcessProbe()).TryGetValue(out var l) ? l : null;
        if (held is null)
            return Failed(spec, [], null, $"another kodemancer run holds the lock of {spec}");
        var store = new StateStore(paths);
        if (!store.Load(spec).TryGetValue(out var snapshot))
            return Failed(spec, [], null, store.Load(spec).Error.ToString());
        // M3-22k: every skill the tasks use is bound with the plan (DLV-005): a first approval judges changes against the project
        // copy and promotes new and changed skills; a re-approval binds the spec's own copies as they are.
        var skills = SkillPlan.Resolve(paths, spec, folder.Tasks.Tasks, promote: snapshot.State is null);
        if (skills.Errors.Count > 0)
            return Failed(spec, [], null, "the plan's skills: " + string.Join("; ", skills.Errors.Select(e => $"{e.Code}: {e.Detail}")));
        var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id : GitIdentity.From(null, null);
        string? baseBranch = null, baseSha = null;
        ApprovalOutcome? committed = null;
        if (snapshot.State is null)
        {
            if (!GitTreeReader.Head(main).TryGetValue(out var head))
                return Failed(spec, [], null, "the repository has no commit to build on");
            var files = PlanApproval.Files(spec, folder.SpecBytes, folder.TaskFiles,
                skills.Skills.Where(s => s.Approved is not null).Select(s => (s.Name, s.Approved!)));
            var approved = PlanApproval.Approve(main, spec, head, files, who, DateTimeOffset.UtcNow);
            if (!approved.TryGetValue(out var outcome))
                return Failed(spec, [], null, $"{approved.Error.Code}: {approved.Error.Detail}");
            committed = outcome;
            // M2-19: the user's branch and where it was, for the fast-forward at COMPLETED (null when HEAD is detached). A
            // resumed approval started from the plan commit's parent, whatever HEAD is now.
            var from = outcome.AlreadyApproved && GitBranches.FirstParent(main, outcome.Tip).TryGetValue(out var parent) && parent is not null ? parent : head;
            if (GitBranches.HeadRef(main).TryGetValue(out var headRef) && headRef?.StartsWith("refs/heads/", StringComparison.Ordinal) == true)
                (baseBranch, baseSha) = (headRef["refs/heads/".Length..], from);
        }
        if (SkillPlan.Apply(paths, spec, skills.Skills, recordApproval: snapshot.State is null) is { } notApplied)
            return Failed(spec, [], committed, $"{notApplied.Code}: the approved skills cannot be written: {notApplied.Detail}");
        var state = snapshot.State ?? new SpecState { SpecId = spec, Status = SpecStatus.InProgress, BaseBranch = baseBranch, BaseSha = baseSha };
        var tasks = folder.Tasks.Tasks.Select(t => Refresh(state.Tasks.FirstOrDefault(s => s.TaskId == t.Id) ?? new TaskState { TaskId = t.Id }, folder.Hash(t.Id)));
        var next = state with
        {
            Approval = new SpecApproval(DateTimeOffset.UtcNow, who.Name, AtomicFile.Hash(folder.SpecBytes)),
            SkillHashes = SkillPlan.Hashes(skills.Skills),
            Tasks = [.. tasks, .. state.Tasks.Where(s => folder.Tasks.Tasks.All(t => t.Id != s.TaskId))],
        };
        var saved = store.Save(next, snapshot.Hash);
        if (!saved.IsSuccess)
            return Failed(spec, [], committed, saved.Error.ToString());
        return new ApproveResult(spec, [], committed, folder.Tasks.Tasks.Count, null);
    }

    private static TaskState Refresh(TaskState task, string hash)
    {
        var parked = task is { Status: DeliveryTaskStatus.NeedsYou, NeedsYou: [.., { Kind: NeedsYouKind.ExternalEdit }] };
        return task with
        {
            ApprovalHash = hash,
            // M3-24 review F-01: a planner rewrite made from another approval of the file no longer applies.
            Rewrite = task.Rewrite is { } r && string.Equals(r.FromHash, hash, StringComparison.OrdinalIgnoreCase) ? r : null,
            Status = parked ? task.ResumeStatus ?? DeliveryTaskStatus.Todo : task.Status,
            ResumeStatus = parked ? null : task.ResumeStatus,
        };
    }

    private static ApproveResult Failed(string spec, IReadOnlyList<PlanIssue> warnings, ApprovalOutcome? committed, string message) =>
        new(spec, warnings, committed, 0, HostingError.Of(message));
}
