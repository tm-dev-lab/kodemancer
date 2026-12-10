namespace Kodemancer.Core.Git.Worktrees;

/// <summary>Stable codes of worktree lifecycle results (in addition to <see cref="GitCodes"/>).</summary>
public static class WorktreeCodes
{
    /// <summary>DLV-021: something other than this task's registered worktree is at its path; it never receives commits.</summary>
    public const string PathOccupied = "worktree_path_occupied";

    /// <summary>DLV-021: the task branch is checked out in the main checkout or another worktree.</summary>
    public const string BranchCheckedOut = "branch_checked_out_elsewhere";

    /// <summary>The main checkout's HEAD has no commit yet (M2-01: <c>Worktrees.Add</c> fails on an unborn HEAD).</summary>
    public const string UnbornBase = "unborn_base";

    /// <summary>A branch named like the worktree admin dir exists; <c>Worktrees.Add</c> would reuse and then lose it.</summary>
    public const string NameTaken = "worktree_name_taken";

    /// <summary>The repository config sets <c>core.worktree</c> or <c>core.bare</c>; the worktree-config extension is not enabled there.</summary>
    public const string UnsupportedRepoConfig = "unsupported_repo_config";

    /// <summary>DLV-025: the worktree has uncommitted changes; nothing was removed (the caller reports <c>finalize_dirty</c>).</summary>
    public const string Dirty = "worktree_dirty";

    /// <summary>
    /// DLV-027: the worktree is unregistered and its branch handled, but part of the folder could not be deleted (a held
    /// file on Windows). The orphan sweep removes it later; the caller records a warning and never undoes DONE.
    /// </summary>
    public const string CleanupIncomplete = "cleanup_incomplete";

    /// <summary>A folder at the task path that Git does not register and that was never proven clean: kept, never deleted.</summary>
    public const string Unverified = "worktree_unverified";
}
