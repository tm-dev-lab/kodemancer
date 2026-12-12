using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// A feature whose local state was rebuilt from Git: how many of its tasks are integrated. Review F-05: every rebuilt feature
/// is still to be delivered (saved in progress); one whose tasks are all integrated waits for its final check and hand-off.
/// </summary>
public sealed record RebuiltFeature(string SpecId, string Title, int Done, int Total)
{
    /// <summary>Review round 2 F-06: already on the checked-out branch; saved completed, counted as delivered, never run again.</summary>
    public bool Delivered { get; init; }

    /// <summary>Every task is integrated; the final check and the hand-off are still to come.</summary>
    public bool ReadyToDeliver => !Delivered && Total > 0 && Done == Total;
}

/// <summary>
/// What the rebuild found: features delivered (their spec says COMPLETED on the checked-out branch, or every task is integrated
/// and the checked-out branch already holds the integration branch's tip; each counted once and never rebuilt), features
/// rebuilt from their integration branch (still to deliver), and what could not be rebuilt (coded, said, never guessed at). A
/// delivered feature with its branch is saved completed (round 2 F-06) and counted in <see cref="Delivered"/>, not in <see cref="Rebuilt"/>.
/// </summary>
public sealed record RebuildReport(int Delivered, IReadOnlyList<RebuiltFeature> Rebuilt, IReadOnlyList<DeliveryError> Problems)
{
    public static readonly RebuildReport None = new(0, [], []);

    /// <summary>Something here was set up elsewhere (gap2/IntakeEdges A is shown).</summary>
    public bool Any => Delivered > 0 || Rebuilt.Count > 0 || Problems.Count > 0;
}

/// <summary>Stable codes of the rebuild.</summary>
public static class RebuildCodes
{
    /// <summary>The integration branch holds no plan commit of the feature (made by hand, or history rewritten).</summary>
    public const string PlanCommitMissing = "plan_commit_missing";

    /// <summary>The checked-out branch holds the feature's plan commit but not every task's integration commit (round 3 F-07).</summary>
    public const string PartlyIntegrated = "partly_integrated";
}

/// <summary>
/// M3-23, a Kodemancer project cloned on another computer: <c>.kodemancer/state/</c> never reaches Git, so a clone has the
/// features' plans and integration commits but no local state. On open, when the state folder is missing, each feature
/// with an integration branch is rebuilt from Git: the approved plan is read from its plan commit (written back to the
/// checkout's ignored spec folder when absent, never over a file there), the state starts as at approval, and
/// <see cref="Reconciler.Plan"/> marks DONE what Git proves integrated (DLV-001; no second deriver). A task that was in
/// progress elsewhere starts again (its branch is not in the clone). Only local state is written, plus a local branch at
/// a remote-tracking tip when the clone has no local one; nothing runs (owner: nothing runs until the user says so).
/// </summary>
public static partial class ProjectRebuild
{
    /// <summary>True when the project uses Kodemancer but has no local state yet (cloned, or the state folder was removed).</summary>
    public static bool Needed(string root)
    {
        var paths = new DeliveryPaths(root);
        return !Directory.Exists(paths.StateDir)
            && (Directory.Exists(Path.Combine(paths.Root, "specs")) || HasIntegrationBranches(root));
    }

    public static RebuildReport Run(string root, DateTimeOffset now)
    {
        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var main))
            return new RebuildReport(0, [], [new(opened.Error.Code, opened.Error.Detail)]);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var problems = new List<DeliveryError>();
            var completed = Completed(paths);
            var delivered = completed.Count;
            var refs = GitIntegrationRefs.List(main);
            if (!refs.TryGetValue(out var branches))
                return new RebuildReport(delivered, [], [new(refs.Error.Code, refs.Error.Detail)]);
            branches = branches.Where(b => !completed.Contains(b.SpecId)).ToList(); // review F-05: a delivered feature is counted once
            var store = new StateStore(paths);
            var rebuilt = new List<RebuiltFeature>();
            if ((branches.Count > 0 || SpecFolders(paths).Count > 0) && paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
                return new RebuildReport(delivered, [], [ignore.Error]);
            foreach (var branch in branches.Where(b => store.Load(b.SpecId) is { IsSuccess: true, Value.State: null }))
            {
                var one = Feature(main, paths, branch, now);
                if (!one.TryGetValue(out var feature))
                    problems.Add(one.Error);
                else if (feature.Delivered)
                    delivered++;
                else
                    rebuilt.Add(feature);
            }
            // Round 3 F-07: Kodemancer never pushes its integration branches, so a normal clone has none; its history is the evidence.
            var known = refs.Value.Select(r => r.SpecId).ToHashSet(StringComparer.Ordinal);
            foreach (var spec in SpecFolders(paths).Where(id => !completed.Contains(id) && !known.Contains(id)
                         && store.Load(id) is { IsSuccess: true, Value.State: null }))
            {
                var one = FromHistory(main, paths, spec, now);
                if (!one.TryGetValue(out var feature))
                    problems.Add(one.Error);
                else if (feature is not null)
                    delivered++;
            }
            // Once read without a problem, the rebuild is done: the (ignored) state folder says so, so the card is not shown again.
            if ((delivered > 0 || rebuilt.Count > 0) && problems.Count == 0 && Settle(paths) is { } unsettled)
                problems.Add(unsettled);
            return new RebuildReport(delivered, rebuilt, problems);
        }
    }

    /// <summary>
    /// The feature rebuilt. Review round 2 F-06: one already delivered is saved COMPLETED (the app never writes COMPLETED into
    /// spec.md, which stays DRAFT through approval, so without local state the Board would offer to approve it again); no
    /// branch is created for it.
    /// </summary>
    private static Result<RebuiltFeature, DeliveryError> Feature(GitRepository main, DeliveryPaths paths, IntegrationRef branch, DateTimeOffset now,
        string? baseBranch = null, string? replacing = null)
    {
        var spec = branch.SpecId;
        var plan = GitIntegrationRefs.FindFirstParent(main, branch.Tip, $"plan({spec}): ");
        if (!plan.TryGetValue(out var planCommit) || planCommit is null)
            return new DeliveryError(RebuildCodes.PlanCommitMissing, $"{branch.RefName} has no plan commit of `{spec}`");
        // Review F-05: the checked-out branch already holding the tip is evidence of delivery, read here only; it is never
        // saved as the feature's base branch (unknown: the hand-off says so rather than guess).
        var contained = GitTreeReader.Head(main).TryGetValue(out var headSha)
                        && GitBranches.IsAncestor(main, branch.Tip, headSha) is { IsSuccess: true, Value: true };
        var localRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(spec);
        var integrated = Integrated(main, spec, planCommit, branch.RefName);
        if (!integrated.TryGetValue(out var count))
            return integrated.Error;
        var delivered = contained && count.Total > 0 && count.Done == count.Total;
        if (!branch.Local && !delivered)
        {
            var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id : GitIdentity.From(null, null);
            var created = GitRefs.AdvanceFromExpected(main, localRef, GitRefs.Absent, branch.Tip, $"kodemancer: rebuild {spec} from {branch.RefName}", who);
            if (!created.IsSuccess)
                return new DeliveryError(created.Error.Code, created.Error.Detail);
        }
        if (Restore(main, paths, spec, planCommit) is { } notRestored)
            return notRestored;
        var loaded = SpecFolder.Load(paths, spec);
        if (!loaded.TryGetValue(out var folder))
            return loaded.Error;
        return SaveState(main, paths, spec, folder, planCommit, branch.Tip, branch.RefName, delivered, now, baseBranch, replacing);
    }

    /// <summary>
    /// The feature's local state from Git, as at approval with what the reconciler proves integrated on <paramref name="refName"/>
    /// (<see cref="Reconciler.Plan"/>, DLV-001); <paramref name="delivered"/> saves it COMPLETED (round 2 F-06, round 3 F-07).
    /// </summary>
    private static Result<RebuiltFeature, DeliveryError> SaveState(GitRepository main, DeliveryPaths paths, string spec, SpecFolder folder, string planCommit,
        string tipSha, string refName, bool delivered, DateTimeOffset now, string? baseBranch = null, string? replacing = null)
    {
        var baseSha = GitBranches.FirstParent(main, planCommit).TryGetValue(out var parent) ? parent : null;
        // Review F-03: the approval is the plan commit's, never the files on disk: a task file edited after approval (or added
        // since: no hash) waits for approval as usual (DLV-005).
        var specDir = $"{DeliveryPaths.FolderName}/specs/{spec}/";
        var tasks = folder.Tasks.Tasks.Select(t => new TaskState
        {
            TaskId = t.Id,
            ApprovalHash = ApprovedHash(main, ApprovingCommit(main, spec, planCommit, tipSha, specDir + "tasks/" + t.Id + ".md"),
                specDir + "tasks/" + t.Id + ".md", folder.TaskFiles.First(f => f.FileName == t.Id + ".md").Content),
        }).ToList();
        var view = new GitView(tipSha, folder.Tasks.Tasks.Select(t => new TaskGitView(t.Id,
            GitHistory.FindIntegrationCommit(main, refName, spec, t.Id).TryGetValue(out var c) ? c : null,
            GitRefs.Tip(main, "refs/heads/" + WorktreeLayout.TaskBranch(spec, t.Id)).TryGetValue(out var tip) ? tip : null,
            WorktreeView.Absent)).ToList(), OtherRunLive: false);
        var planned = folder.Tasks.Tasks.ToDictionary(t => t.Id, t => t.Tier, StringComparer.Ordinal);
        foreach (var action in Reconciler.Plan(tasks, planned, view).Actions.Where(a => a.Next is not null))
            tasks[tasks.FindIndex(t => t.TaskId == action.TaskId)] = action.Next!;
        var done = tasks.Count(t => t.Status == DeliveryTaskStatus.Done);
        var state = new SpecState
        {
            SpecId = spec,
            Status = delivered ? SpecStatus.Completed : SpecStatus.InProgress,
            Delivering = done > 0,
            // Review F-05: not known in a clone; BaseHandoff says so (BaseUnknown) instead of guessing. M3-36: a damaged state's
            // own bytes can still name it (RepairDamaged), and only a branch that holds the approval point is kept.
            BaseBranch = delivered || baseSha is null || baseBranch is null
                || !GitRefs.Tip(main, "refs/heads/" + baseBranch).TryGetValue(out var baseTip) || baseTip is null
                || GitBranches.IsAncestor(main, baseSha, baseTip) is not { IsSuccess: true, Value: true } ? null : baseBranch,
            BaseSha = baseSha,
            Approval = new SpecApproval(now, "rebuilt from Git", ApprovedHash(main, planCommit, specDir + "spec.md", folder.SpecBytes) ?? AtomicFile.Hash([])),
            Tasks = tasks,
            SkillHashes = SkillHashes(main, paths, spec, folder, planCommit),
        };
        // M3-36: a damaged file is replaced in one atomic write from the hash it was judged by (never deleted first).
        var saved = new StateStore(paths).Save(state, replacing);
        return saved.IsSuccess ? new RebuiltFeature(spec, folder.Spec.Title, done, tasks.Count) { Delivered = delivered } : saved.Error;
    }

    /// <summary>
    /// M3-22k: the skills the plan commit approved (its <c>skills/&lt;name&gt;/SKILL.md</c>), hashed like the task files; null for a
    /// plan commit without skills (approved before M3-22k: its skills keep working unchecked).
    /// </summary>
    private static Dictionary<string, string>? SkillHashes(GitRepository main, DeliveryPaths paths, string spec, SpecFolder folder, string planCommit)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in folder.Tasks.Tasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal).Where(DeliveryIds.IsValid))
        {
            var onDisk = ProjectSkills.ReadFile(paths, paths.SpecSkillFile(spec, name)).TryGetValue(out var bytes) ? bytes ?? [] : [];
            if (ApprovedHash(main, planCommit, SkillPlan.CommitPath(spec, name), onDisk) is { } hash)
                hashes[name] = hash;
        }
        return hashes.Count > 0 ? hashes : null;
    }

    /// <summary>
    /// Review F-03: the hash approval holds for <paramref name="path"/>: its plan commit blob's, or null when the plan commit has no
    /// such file. A checkout that differs from the blob only in line endings (Git's own conversion on another computer) is the
    /// approved text, so its bytes' hash is kept (else every task of a clone would wait for approval again).
    /// </summary>
    private static string? ApprovedHash(GitRepository main, string? planCommit, string path, byte[] onDisk)
    {
        if (planCommit is null || !GitTreeReader.ReadFile(main, planCommit, path).TryGetValue(out var approved) || approved is null)
            return null;
        return SameText(approved, onDisk) ? AtomicFile.Hash(onDisk) : AtomicFile.Hash(approved);
    }

    /// <summary>
    /// The commit whose approval covers <paramref name="path"/>: the plan commit when it holds the file, else the latest approved
    /// fix round (<c>fix(&lt;spec&gt;): </c>, its tasks added by Plan the fix) on the first-parent line of <paramref name="tipSha"/>
    /// that holds it; null (never approved: waits for approval) otherwise.
    /// </summary>
    private static string? ApprovingCommit(GitRepository main, string spec, string planCommit, string tipSha, string path)
    {
        if (GitTreeReader.ReadFile(main, planCommit, path) is { IsSuccess: true, Value: not null })
            return planCommit;
        for (var at = tipSha; at is not null && at != planCommit;)
        {
            if (!GitIntegrationRefs.FindFirstParent(main, at, $"fix({spec}): ").TryGetValue(out var fix) || fix is null)
                return null;
            if (GitTreeReader.ReadFile(main, fix, path) is { IsSuccess: true, Value: not null })
                return fix;
            at = GitBranches.FirstParent(main, fix).TryGetValue(out var parent) ? parent : null;
        }
        return null;
    }

    private static bool SameText(byte[] a, byte[] b) =>
        a.AsSpan().SequenceEqual(b) || (b.Length >= a.Length && Lf(a).AsSpan().SequenceEqual(Lf(b)));

    private static byte[] Lf(byte[] bytes)
    {
        var list = new List<byte>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
            if (!(bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n'))
                list.Add(bytes[i]);
        return [.. list];
    }

    /// <summary>How many of the plan commit's tasks have an integration commit on <paramref name="refName"/> (nothing written).</summary>
    private static Result<(int Done, int Total), DeliveryError> Integrated(GitRepository main, string spec, string planCommit, string refName)
    {
        var prefix = $"{DeliveryPaths.FolderName}/specs/{spec}/tasks/";
        var files = GitTreeReader.Files(main, planCommit);
        if (!files.TryGetValue(out var all))
            return new DeliveryError(files.Error.Code, files.Error.Detail);
        var ids = all.Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && f.EndsWith(".md", StringComparison.Ordinal))
            .Select(f => f[prefix.Length..^3]).Where(id => !id.Contains('/', StringComparison.Ordinal)).ToList();
        var done = ids.Count(id => GitHistory.FindIntegrationCommit(main, refName, spec, id) is { IsSuccess: true, Value: not null });
        return (done, ids.Count);
    }

    /// <summary>The state folder, made once the rebuild read everything (<see cref="Needed"/> is then false).</summary>
    private static DeliveryError? Settle(DeliveryPaths paths)
    {
        if (paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
            return ignore.Error;
        try
        {
            Directory.CreateDirectory(paths.StateDir);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>The plan commit's spec folder, written to the checkout where a file is missing (an existing file is the user's).</summary>
    private static DeliveryError? Restore(GitRepository main, DeliveryPaths paths, string spec, string planCommit)
    {
        var prefix = $"{DeliveryPaths.FolderName}/specs/{spec}/";
        var files = GitTreeReader.Files(main, planCommit);
        if (!files.TryGetValue(out var all))
            return new DeliveryError(files.Error.Code, files.Error.Detail);
        var root = Path.GetDirectoryName(paths.Root)!;
        foreach (var file in all.Where(f => f.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var target = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(target))
                continue;
            var bytes = GitTreeReader.ReadFile(main, planCommit, file);
            if (!bytes.TryGetValue(out var content) || content is null)
                return new DeliveryError(GitCodes.NotFound, $"{file} cannot be read from {planCommit[..8]}");
            var written = AtomicFile.Write(target, content, null);
            if (!written.IsSuccess)
                return written.Error;
        }
        return null;
    }

    /// <summary>The features whose spec folder says COMPLETED on the checked-out branch (by folder name, the spec id).</summary>
    private static HashSet<string> Completed(DeliveryPaths paths)
    {
        var specs = Path.Combine(paths.Root, "specs");
        if (!Directory.Exists(specs))
            return [];
        return Directory.EnumerateDirectories(specs).Where(d => File.Exists(Path.Combine(d, "spec.md")))
            .Where(d => SpecHeader.Parse(SharedText(Path.Combine(d, "spec.md"))) is { IsSuccess: true } h && h.Value.Status == "COMPLETED")
            .Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private static string SharedText(string file)
    {
        var read = AtomicFile.Read(file);
        return read.TryGetValue(out var s) && s.Exists ? System.Text.Encoding.UTF8.GetString(s.Bytes) : "";
    }

    private static bool HasIntegrationBranches(string root)
    {
        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var git))
            return false;
        using (git)
            return GitIntegrationRefs.List(git) is { IsSuccess: true } refs && refs.Value.Count > 0;
    }
}
