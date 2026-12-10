using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Git.Worktrees;

/// <summary>
/// What a sweep did. <see cref="Kept"/> lists orphans never deleted: not proven clean (no removal marker), links, or not
/// folders; <see cref="Failed"/> lists what could not be pruned or deleted this time (retried at the next sweep).
/// </summary>
public sealed record SweepReport(IReadOnlyList<string> Pruned, IReadOnlyList<string> Removed, IReadOnlyList<string> Kept, IReadOnlyList<string> Failed);

/// <summary>Start-up sweep of app worktrees (DLV-026, DLV-027) and stale Git lock clearing after a dead run.</summary>
public static class WorktreeSweep
{
    /// <summary>
    /// 1. Admin dirs (listed as files, not through <c>repo.Worktrees</c>) whose folder is inside the app's root and gone are
    /// pruned natively; the user's own worktrees are never touched. 2. Under the root, and only there (canonical, links
    /// refused, DLV-026), a task folder Git no longer registers is deleted only when a removal marker proves it was clean
    /// when its removal began; any other orphan is kept and reported (Git can no longer tell whether it is dirty).
    /// A folder still registered and valid is not an orphan. Empty spec folders are removed (DLV-028).
    /// </summary>
    public static Result<SweepReport, GitError> Run(GitRepository main, WorktreeLayout layout) =>
        Run(main, layout, WorktreeAdmin.DeleteFolder);

    internal static Result<SweepReport, GitError> Run(GitRepository main, WorktreeLayout layout, Action<string> deleteFolder)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(layout);
        return GitBoundary.Run<SweepReport>(() =>
        {
            List<string> pruned = [], removed = [], kept = [], failed = [], registered = [];
            foreach (var admin in WorktreeAdmin.List(main))
            {
                if (WorktreeAdmin.Folder(admin) is not { } folder || !layout.Contains(folder))
                    continue;
                if (File.Exists(Path.Combine(folder, ".git")))
                {
                    registered.Add(folder);
                    continue;
                }

                if (GitRefs.PruneWorktree(main, Path.GetFileName(admin)).IsSuccess)
                {
                    pruned.Add(folder);
                    continue;
                }

                failed.Add(folder);
                registered.Add(folder); // still registered: never treated as an orphan
            }

            var root = layout.RepoRoot;
            var specDirs = Directory.Exists(root) ? Directory.EnumerateFileSystemEntries(root).ToList() : [];
            foreach (var specDir in specDirs)
            {
                if (WorktreeLayout.IsLink(specDir) || !Directory.Exists(specDir) || !layout.Contains(specDir))
                {
                    kept.Add(specDir);
                    continue;
                }

                foreach (var entry in Directory.EnumerateFileSystemEntries(specDir).Where(e => !e.EndsWith(MarkerSuffix, StringComparison.Ordinal)))
                {
                    if (registered.Any(r => WorktreeAdmin.SamePath(r, entry)))
                        continue;
                    var marker = WorktreeLayout.RemovalMarker(entry);
                    if (WorktreeLayout.IsLink(entry) || !Directory.Exists(entry) || !layout.Contains(entry) || !File.Exists(marker))
                        kept.Add(entry);
                    else if (WorktreeAdmin.TryDeleteFolder(entry, deleteFolder))
                        removed.Add(entry);
                    else
                        failed.Add(entry);
                }

                foreach (var marker in Directory.EnumerateFiles(specDir, "*" + MarkerSuffix))
                {
                    var task = marker[..^MarkerSuffix.Length];
                    if (TaskWorktrees.Exists(task))
                        continue;
                    // M2-14: the marker is the only proof that Add's stray branch is ours (a kill inside Add leaves it); it goes
                    // with the marker, as Undo drops it, or the task's next create is refused (worktree_name_taken).
                    var (specId, taskId) = (Path.GetFileName(specDir), Path.GetFileName(task));
                    if (GitNames.CheckId(specId, "spec") is null && GitNames.CheckId(taskId, "task") is null
                        && main.Repo.Refs["refs/heads/" + WorktreeLayout.AdminName(specId, taskId)] is { } stray)
                        main.Repo.Refs.Remove(stray);
                    File.Delete(marker);
                }

                WorktreeAdmin.DeleteIfEmpty(specDir);
            }

            return new SweepReport(pruned, removed, kept, failed);
        });
    }

    /// <summary>
    /// Deletes stale <c>*.lock</c> files left by a killed run, only in git dirs the app owns for the proof's spec: the admin
    /// dirs of its worktrees under the app root, and its refs <c>refs/heads/kodemancer-task/&lt;spec&gt;/*</c> and
    /// <c>refs/heads/kodemancer/&lt;spec&gt;</c> (exact prefixes, so a user branch like <c>kodemancer-x</c> is never touched),
    /// and the lock of the stray branch <c>Worktrees.Add</c> names after each of the spec's worktrees (exact recomputed names,
    /// M2-28). The main <c>index.lock</c> and <c>packed-refs.lock</c> are never cleared: they are shared with the user. <paramref name="proof"/> exists only when the run lock was taken over from
    /// a dead process (<see cref="RunLock.Takeover"/>).
    /// </summary>
    public static Result<IReadOnlyList<string>, GitError> ClearStaleLocks(GitRepository main, WorktreeLayout layout, StaleRunTakeover proof)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(proof);
        if (GitNames.CheckId(proof.SpecId, "spec") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            var spec = proof.SpecId;
            var specDir = WorktreeLayout.Canonical(layout.SpecDir(spec)) + Path.DirectorySeparatorChar;
            var locks = new List<string>();
            foreach (var admin in WorktreeAdmin.List(main))
            {
                if (WorktreeAdmin.Folder(admin) is { } folder && layout.Contains(folder)
                    && WorktreeLayout.Canonical(folder).StartsWith(specDir, GitNames.PathComparison))
                    locks.AddRange(Directory.EnumerateFiles(admin, "*.lock"));
            }

            var heads = Path.Combine(main.GitDir, "refs", "heads");
            var taskRefs = Path.Combine(heads, "kodemancer-task", spec);
            if (Directory.Exists(taskRefs) && !WorktreeLayout.IsLink(taskRefs) && !WorktreeLayout.IsLink(Path.GetDirectoryName(taskRefs)!))
                locks.AddRange(Directory.EnumerateFiles(taskRefs, "*.lock"));
            if (!WorktreeLayout.IsLink(Path.Combine(heads, "kodemancer")))
                locks.Add(Path.Combine(heads, "kodemancer", spec + ".lock"));
            if (!WorktreeLayout.IsLink(heads))
                locks.AddRange(AddBranchLocks(main, layout, spec, heads));

            var cleared = locks.Where(l => File.Exists(l) && !WorktreeLayout.IsLink(l)).ToList();
            foreach (var l in cleared)
                File.Delete(l);
            return Result.Ok<IReadOnlyList<string>, GitError>(cleared);
        });
    }

    /// <summary>
    /// M2-28: <c>Worktrees.Add</c> also writes the stray branch <c>refs/heads/&lt;AdminName(spec, task)&gt;</c>, so a kill there
    /// can leave <c>&lt;name&gt;.lock</c> at the top of <c>refs/heads</c>, which then blocks the stray branch's removal
    /// (git_locked). Only exact names recomputed from the spec's own tasks (its task branches, task folders and markers) are
    /// candidates; a user's lock with a look-alike name never matches the hash.
    /// </summary>
    private static IEnumerable<string> AddBranchLocks(GitRepository main, WorktreeLayout layout, string spec, string heads)
    {
        var prefix = "refs/heads/" + WorktreeLayout.TaskBranch(spec, "");
        var tasks = main.Repo.Refs.Select(r => r.CanonicalName).Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n => n[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
        var specDir = layout.SpecDir(spec);
        if (Directory.Exists(specDir) && !WorktreeLayout.IsLink(specDir))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(specDir))
            {
                var file = Path.GetFileName(entry);
                tasks.Add(file.EndsWith(MarkerSuffix, StringComparison.Ordinal) ? file[..^MarkerSuffix.Length] : file);
            }
        }
        return tasks.Where(t => GitNames.CheckId(t, "task") is null)
            .Select(t => Path.Combine(heads, WorktreeLayout.AdminName(spec, t) + ".lock"));
    }

    private const string MarkerSuffix = WorktreeLayout.MarkerSuffix;
}
