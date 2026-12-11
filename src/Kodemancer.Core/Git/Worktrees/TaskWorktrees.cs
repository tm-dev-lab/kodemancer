using Kodemancer.Core.Models;

namespace Kodemancer.Core.Git.Worktrees;

/// <summary>A task's worktree: its folder, branch and admin name; <see cref="Attached"/> when it already existed (DLV-021).</summary>
public sealed record TaskWorktree(string SpecId, string TaskId, string Path, string Branch, string AdminName, bool Attached);

/// <summary>
/// Create, attach or refuse a task worktree (DLV-021) and remove it (DLV-025, 027, 028). All Git state is read from files
/// or through the main repository; config is never touched on a worktree <c>Repository</c> (M2-01 trap).
/// </summary>
public static class TaskWorktrees
{
    /// <summary>
    /// DLV-021: an existing registered worktree of this task on its branch is attached (pins re-ensured, work kept); anything
    /// else at the path is <see cref="WorktreeCodes.PathOccupied"/>; a branch checked out elsewhere is refused. Otherwise the
    /// worktree is added on the task branch, which is created at <paramref name="baseSha"/> only when missing (never reset).
    /// </summary>
    public static Result<TaskWorktree, GitError> CreateOrAttach(GitRepository main, WorktreeLayout layout, string specId, string taskId,
        string baseSha, GitIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckId(specId, "spec") ?? GitNames.CheckId(taskId, "task") ?? GitNames.CheckSha(baseSha, "base")) is { } invalid)
            return invalid;
        if (main.IsWorktree)
            return new GitError(GitCodes.InvalidArgument, "worktrees are created from the main checkout");
        var path = layout.TaskPath(specId, taskId);
        var branch = WorktreeLayout.TaskBranch(specId, taskId);
        var branchRef = "refs/heads/" + branch;
        var name = WorktreeLayout.AdminName(specId, taskId);
        var admin = WorktreeAdmin.Dir(main, name);
        var result = new TaskWorktree(specId, taskId, path, branch, name, Attached: false);
        var marker = WorktreeLayout.RemovalMarker(path);
        return GitBoundary.Run<TaskWorktree>(() =>
        {
            if (!layout.Contains(path)) // DLV-026: a linked spec folder would make Undo delete outside the root
                return new GitError(WorktreeCodes.PathOccupied, "the task path resolves outside the app's worktree root", [path]);
            // A marker means our own unfinished create (killed or failed) or removal: never handed out, rebuilt instead.
            if (File.Exists(marker) && !Undo(main, name, path))
                return new GitError(WorktreeCodes.PathOccupied, "leftovers of an unfinished create could not be deleted", [path]);
            if (Exists(path))
            {
                if (!WorktreeAdmin.IsRegistered(admin, path, branchRef))
                    return new GitError(WorktreeCodes.PathOccupied, "the task path holds something that is not this task's worktree", [path]);
                if (WorktreePins.EnableWorktreeConfig(main) is { } unsupported)
                    return unsupported;
                WorktreePins.Write(admin);
                return result with { Attached = true };
            }

            // The folder is gone but Git still registers it: prune only that (flags 0 keeps a valid worktree, DLV-026).
            if (Directory.Exists(admin) && GitRefs.PruneWorktree(main, name) is { IsSuccess: false } prune)
                return prune.Error.Code == GitCodes.WorktreeStillValid ? new GitError(WorktreeCodes.PathOccupied, "the admin dir points elsewhere", [admin]) : prune.Error;
            if (WorktreeAdmin.IsCheckedOut(main, branchRef))
                return new GitError(WorktreeCodes.BranchCheckedOut, $"'{branch}' is checked out elsewhere");
            if (main.Repo.Info.IsHeadUnborn)
                return new GitError(WorktreeCodes.UnbornBase, "the repository has no commit yet");
            if (main.Repo.Refs["refs/heads/" + name] is not null)
                return new GitError(WorktreeCodes.NameTaken, $"a branch named '{name}' already exists");
            if (WorktreePins.EnableWorktreeConfig(main) is { } refused)
                return refused;
            if (main.Repo.Refs[branchRef] is null
                && GitRefs.AdvanceFromExpected(main, branchRef, GitRefs.Absent, baseSha, "kodemancer: task branch", identity) is { IsSuccess: false } created)
                return created.Error;

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); // libgit2 creates only the last component (M2-01)
            File.WriteAllText(marker, ""); // until the second checkout is done, the folder is app debris (kill-safe)
            try
            {
                main.Repo.Worktrees.Add(branch, name, path, isLocked: false);
                main.Repo.Refs.Remove("refs/heads/" + name); // M2-01: Add also creates refs/heads/<name> at HEAD; checked absent above
                WorktreePins.Write(admin);
                WorktreePins.RefreshCheckout(path);
                File.Delete(marker);
            }
            catch
            {
                _ = Undo(main, name, path); // debris left (marker kept) is rebuilt by the next create; the task branch is kept
                throw;
            }

            return result;
        });
    }

    /// <summary>
    /// Removes a task worktree, then its branch (DLV-028), then the spec folder when empty. A dirty worktree is never removed
    /// (<see cref="WorktreeCodes.Dirty"/>, DLV-025; <c>Prune</c> does not check). A folder that cannot be fully deleted after
    /// retries is left for <see cref="WorktreeSweep"/> and reported as <see cref="WorktreeCodes.CleanupIncomplete"/> (DLV-027).
    /// </summary>
    /// <param name="crashPoint">Test seam: called with each <see cref="WorktreeCrashPoints"/> name; a test throws to simulate a kill.</param>
    public static Result<bool, GitError> Remove(GitRepository main, WorktreeLayout layout, string specId, string taskId, Action<string>? crashPoint = null) =>
        Remove(main, layout, specId, taskId, WorktreeAdmin.DeleteFolder, crashPoint: crashPoint);

    /// <summary>
    /// Removes an app-owned scratch worktree (M2-10's base proof on a candidate) like <see cref="Remove(GitRepository, WorktreeLayout, string, string, Action{string})"/>
    /// but without the DLV-025 dirty check: it never holds human work, only what the proof left behind (build outputs).
    /// </summary>
    internal static Result<bool, GitError> RemoveScratch(GitRepository main, WorktreeLayout layout, string specId, string scratchId) =>
        Remove(main, layout, specId, scratchId, WorktreeAdmin.DeleteFolder, discardChanges: true);

    private static Result<bool, GitError> DefaultPrune(GitRepository main, string name) => GitRefs.PruneWorktree(main, name, evenIfValid: true);

    /// <param name="prune">Test seam for the registered worktree's prune (M3-29: the fallback when libgit2 refuses it).</param>
    internal static Result<bool, GitError> Remove(GitRepository main, WorktreeLayout layout, string specId, string taskId, Action<string> deleteFolder,
        bool discardChanges = false, Action<string>? crashPoint = null, Func<GitRepository, string, Result<bool, GitError>>? prune = null)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(layout);
        if ((GitNames.CheckId(specId, "spec") ?? GitNames.CheckId(taskId, "task")) is { } invalid)
            return invalid;
        var path = layout.TaskPath(specId, taskId);
        var branchRef = "refs/heads/" + WorktreeLayout.TaskBranch(specId, taskId);
        var name = WorktreeLayout.AdminName(specId, taskId);
        var admin = WorktreeAdmin.Dir(main, name);
        var marker = WorktreeLayout.RemovalMarker(path);
        return GitBoundary.Run<bool>(() =>
        {
            if (Directory.Exists(admin) && WorktreeAdmin.IsRegistered(admin, path, branchRef))
            {
                // M3-29: Remove can exit with the worktree still whole after writing the marker (a lock, a kill), and the person
                // may keep editing it, so a worktree Git can still open is always checked (DLV-025). Only one it can no longer
                // open (a kill inside the prune: NTFS deletes `commondir` first) passes on its marker, proven clean back then.
                var marked = File.Exists(marker);
                if (!discardChanges && Dirt(path) is { } dirt && (!marked || dirt.Code != GitCodes.NotARepository))
                {
                    if (marked && dirt.Code == WorktreeCodes.Dirty)
                        File.Delete(marker); // its "proven clean" no longer holds: Undo and the sweep must not delete this folder
                    return dirt;
                }
                if (!marked)
                    File.WriteAllText(marker, ""); // proven clean: the sweep may delete what a held file leaves behind
                crashPoint?.Invoke(WorktreeCrashPoints.AfterRemovalMarked);
                if ((prune ?? DefaultPrune)(main, name) is { IsSuccess: false } pruned)
                {
                    // Half-pruned debris libgit2 refuses to open is deleted here, as Git's own prune drops an entry it cannot
                    // read; a lock is still honoured (reported as git_locked whatever libgit2's code).
                    if (File.Exists(Path.Combine(admin, "locked")))
                        return new GitError(GitCodes.Locked, "the worktree is locked; it is kept: " + pruned.Error.Detail, [admin]);
                    if (pruned.Error.Code == GitCodes.Locked)
                        return pruned.Error;
                    Directory.Delete(admin, recursive: true);
                }
            }
            else if (File.Exists(marker))
            {
                // M2-14: a kill inside Add leaves a valid-looking admin dir on Add's stray branch, which a plain prune refuses
                // forever; marked debris is dropped as CreateOrAttach drops it (DLV-026: only inside the app's root). What a
                // held file leaves is reported below as cleanup_incomplete, as before.
                // M3-29: a whole worktree whose HEAD the person switched off the task branch is marked yet unregistered: one Git
                // can still open is checked first (DLV-025), unless it is still on Add's stray branch (M2-14: files not yet
                // checked out read as deleted). Only debris Git cannot open (not_a_repository) is dropped on its marker.
                if (!discardChanges && Exists(path) && !(Directory.Exists(admin) && WorktreeAdmin.HeadIs(admin, "refs/heads/" + name))
                    && Dirt(path) is { } dirt && dirt.Code != GitCodes.NotARepository)
                {
                    if (dirt.Code == WorktreeCodes.Dirty)
                        File.Delete(marker); // no longer proven clean: Undo and the sweep must not delete this folder
                    return dirt;
                }
                if (layout.Contains(path))
                    _ = Undo(main, name, path);
            }
            else if (Exists(path))
            {
                return new GitError(WorktreeCodes.Unverified, "the task path is not a registered worktree; it is kept", [path]);
            }
            else if (Directory.Exists(admin) && GitRefs.PruneWorktree(main, name) is { IsSuccess: false } stale)
            {
                return stale.Error;
            }

            var folderGone = !Exists(path) || (layout.Contains(path) && WorktreeAdmin.TryDeleteFolder(path, deleteFolder));
            if (main.Repo.Refs[branchRef] is { } branch)
            {
                if (WorktreeAdmin.IsCheckedOut(main, branchRef))
                    return new GitError(WorktreeCodes.BranchCheckedOut, "the task branch is checked out elsewhere; not deleted", [branchRef]);
                main.Repo.Refs.Remove(branch);
            }

            if (!folderGone)
                return new GitError(WorktreeCodes.CleanupIncomplete, "the worktree folder could not be fully deleted; the orphan sweep retries", [path]);
            if (File.Exists(marker)) // nothing was there: the spec folder may be gone, and File.Delete throws on a missing folder
                File.Delete(marker);
            WorktreeAdmin.DeleteIfEmpty(layout.SpecDir(specId));
            return true;
        });
    }

    /// <summary>
    /// M3-29: deletes a DONE task's branch only while its tip is <paramref name="reviewedSha"/> (the integrated work) and no
    /// registered worktree has it checked out; a branch that moved is kept. True when the branch is gone (or was absent).
    /// </summary>
    public static Result<bool, GitError> DropIntegratedBranch(GitRepository main, string specId, string taskId, string reviewedSha)
    {
        ArgumentNullException.ThrowIfNull(main);
        if ((GitNames.CheckId(specId, "spec") ?? GitNames.CheckId(taskId, "task")) is { } invalid)
            return invalid;
        var branchRef = "refs/heads/" + WorktreeLayout.TaskBranch(specId, taskId);
        return GitBoundary.Run<bool>(() =>
        {
            if (main.Repo.Refs[branchRef] is not { } branch)
                return true;
            if (branch.ResolveToDirectReference()?.TargetIdentifier != reviewedSha || WorktreeAdmin.IsCheckedOut(main, branchRef))
                return false;
            main.Repo.Refs.Remove(branch);
            return true;
        });
    }

    /// <summary>DLV-025: uncommitted changes outside <c>.kodemancer/state/</c> and <c>.kodemancer/logs/</c>, as a coded error.</summary>
    internal static GitError? Dirt(string path)
    {
        var opened = GitRepository.Open(path);
        if (!opened.TryGetValue(out var wt))
            return opened.Error;
        using (wt)
        {
            var status = GitStatus.Read(wt);
            if (!status.TryGetValue(out var changes))
                return status.Error;
            var dirty = changes.SelectMany(c => c.Paths)
                .Where(p => !GitStaging.ExcludedFolders.Any(f => p.StartsWith(f, GitNames.PathComparison))).ToList();
            return dirty.Count == 0 ? null : new GitError(WorktreeCodes.Dirty, "the worktree has uncommitted changes; it is kept", dirty);
        }
    }

    /// <summary>Drops a marked (never handed out) worktree: admin, folder, Add's stray branch, then the marker. True when gone.</summary>
    private static bool Undo(GitRepository main, string name, string path)
    {
        try
        {
            if (Directory.Exists(WorktreeAdmin.Dir(main, name)))
                _ = GitRefs.PruneWorktree(main, name, evenIfValid: true);
            if (main.Repo.Refs["refs/heads/" + name] is { } stray)
                main.Repo.Refs.Remove(stray); // with a marker present, Add made it (NameTaken was checked first)
            if (Exists(path) && !WorktreeAdmin.TryDeleteFolder(path, WorktreeAdmin.DeleteFolder))
                return false;
            File.Delete(WorktreeLayout.RemovalMarker(path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibGit2Sharp.LibGit2SharpException)
        {
            System.Diagnostics.Trace.TraceWarning($"worktree add undo incomplete for '{name}': {ex.Message}");
            return false;
        }
    }

    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || WorktreeLayout.IsLink(path);
}

/// <summary>Named points inside worktree removal where a kill must be resumable (M3-29).</summary>
public static class WorktreeCrashPoints
{
    public const string AfterRemovalMarked = "after_removal_marked";

    public static readonly IReadOnlyList<string> All = [AfterRemovalMarked];
}
