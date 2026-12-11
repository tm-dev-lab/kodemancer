using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// M3-36: the person's branch brought into a feature's integration branch, in the object database only (no index, no working
/// tree, no hook, nothing signed), as one unreferenced merge commit whose first parent is the integration tip and whose second
/// is the base tip. The caller moves the integration ref with <see cref="GitRefs.AdvanceFromExpected"/>; the person's branch is
/// never touched, nothing is pushed or rewritten.
/// </summary>
public static class GitMerge
{
    /// <summary>The paths changed on each side since the two commits' merge base; null when they share no history.</summary>
    public static Result<(IReadOnlyList<string> Ours, IReadOnlyList<string> Theirs)?, GitError> ChangedOnBothSides(GitRepository repo, string ours, string theirs)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(ours, "ours") ?? GitNames.CheckSha(theirs, "theirs")) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(ours) is not { } o || repo.Repo.Lookup<Commit>(theirs) is not { } t)
                return new GitError(GitCodes.NotFound, "a side is not a commit in this repository");
            if (repo.Repo.ObjectDatabase.FindMergeBase(o, t) is not { } mergeBase)
                return Result.Ok<(IReadOnlyList<string>, IReadOnlyList<string>)?, GitError>(null);
            return Result.Ok<(IReadOnlyList<string>, IReadOnlyList<string>)?, GitError>((Paths(repo, mergeBase, o), Paths(repo, mergeBase, t)));
        });
    }

    /// <summary>Every path a side touched (both names of a rename), so a moved file counts on both of its paths.</summary>
    private static List<string> Paths(GitRepository repo, Commit from, Commit to) =>
        repo.Repo.Diff.Compare<TreeChanges>(from.Tree, to.Tree, new CompareOptions { Similarity = SimilarityOptions.Renames })
            .SelectMany(c => new[] { c.Path, c.OldPath }).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The merge commit's SHA, or <see cref="GitCodes.Conflict"/> with the conflicting paths. The message is stored as given.
    /// </summary>
    public static Result<string, GitError> Merge(GitRepository repo, string ours, string theirs, string message, GitIdentity identity, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckSha(ours, "ours") ?? GitNames.CheckSha(theirs, "theirs")) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(ours) is not { } o || repo.Repo.Lookup<Commit>(theirs) is not { } t)
                return new GitError(GitCodes.NotFound, "a side is not a commit in this repository");
            var odb = repo.Repo.ObjectDatabase;
            var merge = odb.MergeCommits(o, t, new MergeTreeOptions());
            if (merge.Status != MergeTreeStatus.Succeeded)
            {
                var paths = merge.Conflicts?.Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor)?.Path).OfType<string>()
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [];
                return new GitError(GitCodes.Conflict, $"bringing {theirs[..8]} into {ours[..8]} conflicts", paths);
            }
            var signature = identity.ToSignature(when);
            var commit = odb.CreateCommit(signature, signature, message, merge.Tree, [o, t], prettifyMessage: false);
            return Result.Ok<string, GitError>(commit.Sha);
        });
    }
}
