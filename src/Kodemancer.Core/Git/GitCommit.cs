using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// DLV-022: the app commits what an agent left uncommitted in a task worktree. The folder must be a linked worktree
/// (never the main checkout) whose HEAD is the expected branch; then everything is staged through
/// <see cref="GitStaging.StageAll"/> (DLV-086), the index becomes one commit on the current tip, and the branch moves
/// only from that tip (compare-and-swap). No hooks run and nothing is signed (M2-01). Config is never read here.
/// </summary>
public static class GitCommit
{
    /// <summary>The new commit's SHA, or null when nothing was left to commit.</summary>
    public static Result<string?, GitError> CommitLeftovers(string worktreePath, string branchRef, string message, GitIdentity identity,
        DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (GitNames.CheckRef(branchRef) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        if (Check(worktreePath, branchRef) is { } wrong)
            return wrong;
        var staged = GitStaging.StageAll(worktreePath);
        if (!staged.IsSuccess)
            return staged.Error;
        var opened = GitRepository.Open(worktreePath);
        if (!opened.TryGetValue(out var repo))
            return opened.Error;
        using (repo)
        {
            return GitBoundary.Run<string?>(() =>
            {
                var tip = repo.Repo.Head.Tip;
                var tree = repo.Repo.Index.WriteToTree();
                if (tip is null || tree.Id == tip.Tree.Id)
                    return Result.Ok<string?, GitError>(null);
                var signature = identity.ToSignature(when);
                var commit = repo.Repo.ObjectDatabase.CreateCommit(signature, signature, message, tree, [tip], prettifyMessage: false);
                var moved = GitRefs.AdvanceFromExpected(repo, branchRef, tip.Sha, commit.Sha, "kodemancer: commit leftovers", identity);
                return moved.IsSuccess ? Result.Ok<string?, GitError>(commit.Sha) : moved.Error;
            });
        }
    }

    /// <summary>DLV-022: the folder is a linked worktree on <paramref name="branchRef"/>; null when it is.</summary>
    private static GitError? Check(string worktreePath, string branchRef)
    {
        var opened = GitRepository.Open(worktreePath);
        if (!opened.TryGetValue(out var repo))
            return opened.Error;
        using (repo)
        {
            if (!repo.IsWorktree)
                return new GitError(GitCodes.InvalidArgument, "leftovers are committed in a task worktree only, never in the main checkout", [worktreePath]);
            var head = repo.Repo.Refs.Head;
            return head is SymbolicReference { TargetIdentifier: var target } && target == branchRef
                ? null
                : new GitError(GitCodes.InvalidArgument, $"the worktree is not on '{branchRef}'", [worktreePath]);
        }
    }
}
