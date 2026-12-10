using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// In-memory squash into an unreferenced candidate commit (M2-01, Q15): the task tip is merged onto the
/// base tip in the object database only, and the result becomes one commit whose single parent is the
/// base tip. No ref, index or working tree changes, no hooks run and nothing is signed (even with
/// <c>commit.gpgsign=true</c>, measured in M2-01). An empty squash still yields a commit (DLV-063).
/// The caller advances the ref with <see cref="GitRefs.AdvanceFromExpected"/>.
/// </summary>
public static class GitSquash
{
    /// <summary>
    /// Returns the candidate's SHA, or <see cref="GitCodes.Conflict"/> with the conflicting paths in
    /// <see cref="GitError.Paths"/>. The message is stored exactly as given (no prettifying).
    /// </summary>
    public static Result<string, GitError> Squash(GitRepository repo, string baseTip, string taskTip, string message,
        GitIdentity identity, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckSha(baseTip, "base tip") ?? GitNames.CheckSha(taskTip, "task tip")) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        return GitBoundary.Run(() =>
        {
            var odb = repo.Repo.ObjectDatabase;
            if (repo.Repo.Lookup<Commit>(baseTip) is not { } baseCommit || repo.Repo.Lookup<Commit>(taskTip) is not { } taskCommit)
                return new GitError(GitCodes.NotFound, "base or task tip is not a commit in this repository");
            var merge = odb.MergeCommits(baseCommit, taskCommit, new MergeTreeOptions());
            if (merge.Status != MergeTreeStatus.Succeeded)
            {
                var paths = merge.Conflicts?.Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor)?.Path).OfType<string>()
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [];
                return new GitError(GitCodes.Conflict, $"squash of {taskTip[..8]} onto {baseTip[..8]} conflicts", paths);
            }

            var signature = identity.ToSignature(when);
            var candidate = odb.CreateCommit(signature, signature, message, merge.Tree, [baseCommit], prettifyMessage: false);
            return Result.Ok<string, GitError>(candidate.Sha);
        });
    }

    /// <summary>
    /// A new unreferenced commit with the parents and message of <paramref name="commit"/> and its tree plus one file at
    /// <paramref name="path"/> (relative, <c>/</c>-separated, replacing any file there): how the receipt enters the
    /// integration commit (DLV-063, O4) without touching an index or working tree.
    /// </summary>
    public static Result<string, GitError> WithFile(GitRepository repo, string commit, string path, byte[] content,
        GitIdentity identity, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(identity);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        if (string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)
            || path.Split('/').Any(p => p is "" or "." or ".." || p.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            return new GitError(GitCodes.InvalidArgument, $"invalid tree path: '{path}'");
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } source)
                return new GitError(GitCodes.NotFound, "the commit is not in this repository");
            var odb = repo.Repo.ObjectDatabase;
            var blob = odb.CreateBlob(new MemoryStream(content, writable: false));
            var tree = odb.CreateTree(TreeDefinition.From(source.Tree).Add(path, blob, Mode.NonExecutableFile));
            var signature = identity.ToSignature(when);
            var result = odb.CreateCommit(signature, signature, source.Message, tree, source.Parents, prettifyMessage: false);
            return Result.Ok<string, GitError>(result.Sha);
        });
    }

    /// <summary>
    /// True when the two commits' trees are byte-identical outside the top-level <c>.kodemancer/</c> folder
    /// (DLV-062): every other top-level entry has the same name, mode and object id. Any error is an
    /// error, never "equal" (DLV-062: a Git error means "run the tests").
    /// </summary>
    public static Result<bool, GitError> TreesEqualExceptState(GitRepository repo, string commitA, string commitB)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(commitA, "first") ?? GitNames.CheckSha(commitB, "second")) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commitA) is not { } a || repo.Repo.Lookup<Commit>(commitB) is not { } b)
                return new GitError(GitCodes.NotFound, "a compared SHA is not a commit in this repository");
            return Result.Ok<bool, GitError>(TopLevel(a.Tree).SetEquals(TopLevel(b.Tree)));
        });
    }

    private static HashSet<(string Name, Mode Mode, ObjectId Id)> TopLevel(Tree tree) =>
        tree.Where(e => !string.Equals(e.Name, ".kodemancer", StringComparison.Ordinal))
            .Select(e => (e.Name, e.Mode, e.Target.Id))
            .ToHashSet();
}
