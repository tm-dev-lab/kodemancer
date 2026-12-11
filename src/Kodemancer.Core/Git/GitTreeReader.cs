using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>One file of a three-dot diff. <see cref="Patch"/> is the unified diff text (empty for a binary file).</summary>
public sealed record FileDiff(string Path, string? OldPath, string Status, int Added, int Deleted, bool Binary, string Patch);

/// <summary>
/// Read-only access to committed trees for the review (M2-09): the <c>base...head</c> diff and the files of a fixed
/// commit, never the live working tree. No ref, index or config is touched.
/// </summary>
public static class GitTreeReader
{
    /// <summary>The commit HEAD points at, or <see cref="GitCodes.NotFound"/> on an unborn branch.</summary>
    public static Result<string, GitError> Head(GitRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return GitBoundary.Run(() => repo.Repo.Head.Tip is { } tip
            ? Result.Ok<string, GitError>(tip.Sha)
            : new GitError(GitCodes.NotFound, "HEAD has no commit"));
    }

    /// <summary>
    /// <c>git diff base...head</c>: from the merge base of the two commits to <paramref name="head"/>, ordered by path.
    /// Renames are detected so a moved file is one entry.
    /// </summary>
    public static Result<IReadOnlyList<FileDiff>, GitError> ThreeDotDiff(GitRepository repo, string baseTip, string head)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(baseTip, "base tip") ?? GitNames.CheckSha(head, "head")) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(baseTip) is not { } b || repo.Repo.Lookup<Commit>(head) is not { } h)
                return new GitError(GitCodes.NotFound, "base or head is not a commit in this repository");
            var mergeBase = repo.Repo.ObjectDatabase.FindMergeBase(b, h);
            var options = new CompareOptions { Similarity = SimilarityOptions.Renames };
            var patch = repo.Repo.Diff.Compare<Patch>(mergeBase?.Tree, h.Tree, options);
            IReadOnlyList<FileDiff> files = patch
                .Select(p => new FileDiff(p.Path, p.OldPath == p.Path ? null : p.OldPath, p.Status.ToString().ToLowerInvariant(),
                    p.LinesAdded, p.LinesDeleted, p.IsBinaryComparison, p.IsBinaryComparison ? "" : p.Patch))
                .OrderBy(f => f.Path, StringComparer.Ordinal)
                .ToList();
            return Result.Ok<IReadOnlyList<FileDiff>, GitError>(files);
        });
    }

    /// <summary>
    /// M3-12: the first parent of <paramref name="commit"/> (an integration commit is a squash with one parent, so this is the
    /// base its diff is read against); null for a root commit.
    /// </summary>
    public static Result<string?, GitError> Parent(GitRepository repo, string commit)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() => repo.Repo.Lookup<Commit>(commit) is { } c
            ? Result.Ok<string?, GitError>(c.Parents.FirstOrDefault()?.Sha)
            : new GitError(GitCodes.NotFound, "not a commit in this repository"));
    }

    /// <summary>Every file path (blobs, recursively) in the tree of <paramref name="commit"/>.</summary>
    public static Result<IReadOnlyList<string>, GitError> Files(GitRepository repo, string commit)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } c)
                return new GitError(GitCodes.NotFound, "not a commit in this repository");
            var paths = new List<string>();
            Walk(c.Tree, paths);
            return Result.Ok<IReadOnlyList<string>, GitError>(paths);
        });
    }

    /// <summary>The bytes of a file in <paramref name="commit"/> (M2-13 receipts); null when the path is not a file there.</summary>
    public static Result<byte[]?, GitError> ReadFile(GitRepository repo, string commit, string path)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            using var stream = (repo.Repo.Lookup<Commit>(commit)?[path]?.Target as Blob)?.GetContentStream();
            using var copy = new MemoryStream();
            stream?.CopyTo(copy);
            return Result.Ok<byte[]?, GitError>(stream is null ? null : copy.ToArray());
        });
    }

    /// <summary>Number of lines of a text file in <paramref name="commit"/>; null when it is missing, binary or unreadable.</summary>
    public static int? LineCount(GitRepository repo, string commit, string path)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var read = GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit)?[path]?.Target is not Blob blob || blob.IsBinary)
                return Result.Ok<int?, GitError>(null);
            var text = blob.GetContentText();
            var lines = text.Count(ch => ch == '\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0);
            return Result.Ok<int?, GitError>(lines);
        });
        return read.TryGetValue(out var n) ? n : null;
    }

    private static void Walk(Tree tree, List<string> paths)
    {
        foreach (var entry in tree)
        {
            if (entry.TargetType == TreeEntryTargetType.Tree)
                Walk((Tree)entry.Target, paths);
            else if (entry.TargetType == TreeEntryTargetType.Blob)
                paths.Add(entry.Path.Replace('\\', '/'));
        }
    }
}
