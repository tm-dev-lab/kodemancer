namespace Kodemancer.Core.Git;

/// <summary>
/// Expected failure of a Git operation: a stable machine code (DLV-008), human detail, and the paths
/// involved when there are any (for example the conflicting paths of a squash). Code reads the code
/// and the paths, never the detail.
/// </summary>
public sealed record GitError(string Code, string Detail, IReadOnlyList<string> Paths)
{
    public GitError(string code, string detail)
        : this(code, detail, [])
    {
    }

    public override string ToString() =>
        Paths.Count == 0 ? $"{Code}: {Detail}" : $"{Code}: {Detail} [{string.Join(", ", Paths)}]";
}

/// <summary>Stable codes of <see cref="GitError"/>.</summary>
public static class GitCodes
{
    /// <summary>An id, ref name, SHA or message failed validation before reaching Git (DLV-007).</summary>
    public const string InvalidArgument = "invalid_argument";

    /// <summary>The path is not a repository's working directory or Git directory (no upward search, DLV-087).</summary>
    public const string NotARepository = "not_a_repository";

    /// <summary>A ref, commit or worktree named by the caller does not exist.</summary>
    public const string NotFound = "not_found";

    /// <summary>An <c>index.lock</c> or ref <c>.lock</c> is held (or stale); clearing stale locks is M2-03's job.</summary>
    public const string Locked = "git_locked";

    /// <summary>The ref no longer points at the expected tip (compare-and-swap lost).</summary>
    public const string BaseMoved = "base_moved";

    /// <summary>The in-memory squash conflicts; <see cref="GitError.Paths"/> lists the paths.</summary>
    public const string Conflict = "squash_conflict";

    /// <summary>A nested <c>.git</c> could not be moved out before staging (DLV-085 c).</summary>
    public const string NestedRepoDetachFailed = "nested_repo_detach_failed";

    /// <summary>Staging would have produced a gitlink or touched the state or logs folder (DLV-085, DLV-086).</summary>
    public const string ForbiddenIndexEntry = "forbidden_index_entry";

    /// <summary>Config was about to be read on a worktree <c>Repository</c>, which drops the shared config (M2-01 trap).</summary>
    public const string WorktreeConfigRefused = "worktree_config_refused";

    /// <summary>Prune refused: the worktree is still valid (its folder exists; DLV-025 is checked by the caller).</summary>
    public const string WorktreeStillValid = "worktree_still_valid";

    /// <summary>The libgit2 native library or one of its functions could not be loaded.</summary>
    public const string NativeUnavailable = "native_unavailable";

    /// <summary>A file-system operation outside libgit2 failed.</summary>
    public const string IoError = "io_error";

    /// <summary>Any other libgit2 failure; the detail carries libgit2's message.</summary>
    public const string GitFailed = "git_failed";
}
