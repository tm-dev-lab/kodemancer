using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// M2-05: an unreferenced commit made of a parent's tree plus some files, built in the object database only (no
/// index, working tree, hooks or signing; M2-01). Plan approval commits spec and tasks this way and advances the
/// integration branch with <see cref="GitRefs.AdvanceFromExpected"/>.
/// </summary>
public static class GitFileCommit
{
    /// <summary>A new commit whose single parent is <paramref name="parent"/> and whose tree adds or replaces <paramref name="files"/>.</summary>
    public static Result<string, GitError> Create(GitRepository repo, string parent, IReadOnlyDictionary<string, byte[]> files,
        string message, GitIdentity identity, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckSha(parent, "parent") ?? CheckPaths(files)) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(parent) is not { } p)
                return new GitError(GitCodes.NotFound, "the parent is not a commit in this repository");
            var signature = identity.ToSignature(when);
            var commit = repo.Repo.ObjectDatabase.CreateCommit(signature, signature, message, Tree(repo, p, files), [p], prettifyMessage: false);
            return Result.Ok<string, GitError>(commit.Sha);
        });
    }

    /// <summary>
    /// True when <paramref name="commit"/> has exactly one parent and its tree equals that parent's tree plus
    /// <paramref name="files"/>: the content an earlier, interrupted <see cref="Create"/> produced (identity and time aside).
    /// </summary>
    public static Result<bool, GitError> HasParentPlusFiles(GitRepository repo, string commit, IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(files);
        if ((GitNames.CheckSha(commit, "commit") ?? CheckPaths(files)) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } c)
                return new GitError(GitCodes.NotFound, "not a commit in this repository");
            var parents = c.Parents.ToList();
            return Result.Ok<bool, GitError>(parents.Count == 1 && Tree(repo, parents[0], files).Id == c.Tree.Id);
        });
    }

    private static Tree Tree(GitRepository repo, Commit parent, IReadOnlyDictionary<string, byte[]> files)
    {
        var odb = repo.Repo.ObjectDatabase;
        var td = TreeDefinition.From(parent.Tree);
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            td.Add(path, odb.CreateBlob(new MemoryStream(content, writable: false)), Mode.NonExecutableFile);
        return odb.CreateTree(td);
    }

    private static GitError? CheckPaths(IReadOnlyDictionary<string, byte[]> files) =>
        files.Keys.FirstOrDefault(path => string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)
            || path.Split('/').Any(p => p is "" or "." or ".." || p.Equals(".git", StringComparison.OrdinalIgnoreCase))) is { } bad
            ? new GitError(GitCodes.InvalidArgument, $"invalid tree path: '{bad}'")
            : null;
}
