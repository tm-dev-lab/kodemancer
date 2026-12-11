using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>Stable codes of the Git states the project intake explains (M3-23, gap2/IntakeEdges C). Never fixed by the app.</summary>
public static class GitHealthCodes
{
    /// <summary>No commit yet: nothing to read or build on (the code <c>plan</c> already uses).</summary>
    public const string NoCommits = "repo_no_commits";

    /// <summary>HEAD is not on a branch.</summary>
    public const string DetachedHead = "detached_head";

    public const string MergeInProgress = "merge_in_progress";

    public const string RebaseInProgress = "rebase_in_progress";

    /// <summary>A cherry-pick, revert, bisect or patch apply is not finished.</summary>
    public const string OperationInProgress = "git_operation_in_progress";

    /// <summary>Files changed and not committed (outside <c>.kodemancer/</c>): said, and the analysis still runs.</summary>
    public const string DirtyTree = "dirty_tree";

    /// <summary>The branch has no upstream: recorded only, never shown (Kodemancer never pushes; gap2/NOTES).</summary>
    public const string NoUpstream = "no_upstream";
}

/// <summary>
/// M3-23: what the repository's Git state means for a first analysis. <see cref="Blocking"/> is the one state that stops it
/// (its code), in the order a person would fix them; <see cref="Changed"/> files are said but do not stop it.
/// </summary>
public sealed record GitHealth(bool NoCommits, bool Detached, string? Operation, int Changed, bool NoUpstream)
{
    public string? Blocking => NoCommits ? GitHealthCodes.NoCommits : Operation ?? (Detached ? GitHealthCodes.DetachedHead : null);

    /// <summary>Reads the state; <paramref name="ignoredFolder"/> (the app's own folder) is not counted as changes.</summary>
    public static Result<GitHealth, GitError> Read(GitRepository repo, string ignoredFolder = ".kodemancer")
    {
        ArgumentNullException.ThrowIfNull(repo);
        var unborn = repo.IsHeadUnborn();
        if (!unborn.TryGetValue(out var noCommits))
            return unborn.Error;
        var status = GitStatus.Read(repo);
        if (!status.TryGetValue(out var changes))
            return status.Error;
        var prefix = ignoredFolder.TrimEnd('/') + "/";
        var changed = changes.SelectMany(c => c.Paths).Where(p => !p.StartsWith(prefix, GitNames.PathComparison)).Distinct(StringComparer.Ordinal).Count();
        return GitBoundary.Run(() =>
        {
            var info = repo.Repo.Info;
            var detached = !noCommits && info.IsHeadDetached;
            var upstream = noCommits || detached || repo.IsWorktree || repo.Repo.Head.TrackedBranch is not null; // a worktree's config is never read
            return Result.Ok<GitHealth, GitError>(new GitHealth(noCommits, detached, OperationCode(info.CurrentOperation), changed, !upstream));
        });
    }

    private static string? OperationCode(CurrentOperation op) => op switch
    {
        CurrentOperation.None => null,
        CurrentOperation.Merge => GitHealthCodes.MergeInProgress,
        CurrentOperation.Rebase or CurrentOperation.RebaseInteractive or CurrentOperation.RebaseMerge
            or CurrentOperation.ApplyMailboxOrRebase => GitHealthCodes.RebaseInProgress,
        _ => GitHealthCodes.OperationInProgress,
    };
}

/// <summary>
/// M3-23: how far the repository moved from the commit a profile was written at: the files changed between that commit and
/// HEAD (tree to tree, renames counted once). Null when the commit is not in this repository (history rewritten).
/// </summary>
public static class GitDrift
{
    public static Result<int?, GitError> ChangedFiles(GitRepository repo, string fromCommit)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(fromCommit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(fromCommit) is not { } from || repo.Repo.Head.Tip is not { } head)
                return Result.Ok<int?, GitError>(null);
            if (from.Sha == head.Sha)
                return Result.Ok<int?, GitError>(0);
            using var changes = repo.Repo.Diff.Compare<TreeChanges>(from.Tree, head.Tree);
            return Result.Ok<int?, GitError>(changes.Count);
        });
    }
}
