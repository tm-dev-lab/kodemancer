using Kodemancer.Core.Models;

namespace Kodemancer.Core.Git;

/// <summary>
/// Where a branch is in use: the checkout's folder and, when it is mid-operation, <c>rebase</c> or <c>bisect</c>
/// (HEAD is then detached, yet the branch is still the one being worked on). <see cref="WorktreePath"/> is null for a
/// linked worktree whose <c>gitdir</c> file is missing or unreadable: its folder is unknown.
/// </summary>
public sealed record BranchCheckout(string? WorktreePath, string? Operation);

/// <summary>Read-only branch facts for M2-19's hand-off to the user's branch.</summary>
public static class GitBranches
{
    /// <summary>The full ref HEAD names (<c>refs/heads/x</c>), or null when HEAD is detached.</summary>
    public static Result<string?, GitError> HeadRef(GitRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return GitBoundary.Run(() => Result.Ok<string?, GitError>(repo.Repo.Info.IsHeadDetached ? null : repo.Repo.Head.CanonicalName));
    }

    /// <summary>True when <paramref name="ancestor"/> is <paramref name="descendant"/> or one of its ancestors.</summary>
    public static Result<bool, GitError> IsAncestor(GitRepository repo, string ancestor, string descendant)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(ancestor, "ancestor") ?? GitNames.CheckSha(descendant, "descendant")) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup(ancestor) is not LibGit2Sharp.Commit a || repo.Repo.Lookup(descendant) is not LibGit2Sharp.Commit d)
                return new GitError(GitCodes.NotFound, "a commit is missing");
            return Result.Ok<bool, GitError>(repo.Repo.ObjectDatabase.FindMergeBase(a, d)?.Sha == a.Sha);
        });
    }

    /// <summary>The first parent of <paramref name="commit"/>, or null for a root commit.</summary>
    public static Result<string?, GitError> FirstParent(GitRepository repo, string commit)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() => repo.Repo.Lookup(commit) is LibGit2Sharp.Commit c
            ? Result.Ok<string?, GitError>(c.Parents.FirstOrDefault()?.Sha)
            : new GitError(GitCodes.NotFound, $"{commit} is not a commit"));
    }

    /// <summary>
    /// Where <paramref name="refName"/> is in use, like git's own "branch is checked out" check: the HEAD of the main
    /// checkout or of any linked worktree (<c>worktrees/&lt;name&gt;/HEAD</c>), or the branch a rebase
    /// (<c>rebase-merge/head-name</c>, <c>rebase-apply/head-name</c>, full ref) or a bisect (<c>BISECT_START</c>, short
    /// name) started from, in each of those admin dirs. Null when it is in use nowhere: moving it then touches no checkout.
    /// </summary>
    public static Result<BranchCheckout?, GitError> CheckedOutAt(GitRepository main, string refName)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (GitNames.CheckRef(refName) is { } invalid)
            return invalid;
        try
        {
            if (InUse(main.GitDir, refName, readHead: false) is { } mainOp)
                return new BranchCheckout(Trim(main.WorkingDirectory ?? main.GitDir), mainOp);
            var head = HeadRef(main);
            if (!head.TryGetValue(out var current))
                return head.Error;
            if (current == refName)
                return new BranchCheckout(Trim(main.WorkingDirectory ?? main.GitDir), null);
            var admin = Path.Combine(main.GitDir, "worktrees");
            if (!Directory.Exists(admin))
                return Result.Ok<BranchCheckout?, GitError>(null);
            foreach (var dir in Directory.EnumerateDirectories(admin).Order(StringComparer.Ordinal))
            {
                if (InUse(dir, refName, readHead: true) is { } op)
                    return new BranchCheckout(WorktreeFolder(dir), op.Length == 0 ? null : op);
            }
            return Result.Ok<BranchCheckout?, GitError>(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GitError(GitCodes.GitFailed, ex.Message);
        }
    }

    /// <summary>"" when HEAD names the ref (<paramref name="readHead"/>), the operation when a rebase or bisect started from it, else null.</summary>
    private static string? InUse(string adminDir, string refName, bool readHead)
    {
        if (readHead && Read(Path.Combine(adminDir, "HEAD")) == "ref: " + refName)
            return "";
        if (Read(Path.Combine(adminDir, "rebase-merge", "head-name")) == refName || Read(Path.Combine(adminDir, "rebase-apply", "head-name")) == refName)
            return "rebase";
        return Read(Path.Combine(adminDir, "BISECT_START")) is { Length: > 0 } bisect && "refs/heads/" + bisect == refName ? "bisect" : null;
    }

    private static string? Read(string file) => File.Exists(file) ? File.ReadAllText(file).Trim() : null;

    /// <summary>
    /// A linked worktree's folder: <c>worktrees/&lt;name&gt;/gitdir</c> names its <c>.git</c> file, relative to the admin
    /// dir when not absolute. Null when that file is missing: no folder is guessed.
    /// </summary>
    private static string? WorktreeFolder(string adminDir) =>
        Read(Path.Combine(adminDir, "gitdir")) is { Length: > 0 } gitFile ? Path.GetDirectoryName(Path.GetFullPath(gitFile, adminDir)) : null;

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(path);
}
