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
    /// <summary>
    /// A new commit whose single parent is <paramref name="parent"/> and whose tree adds or replaces <paramref name="files"/>
    /// (M3-33: after removing <paramref name="removed"/>, the leftovers of an interrupted fix approval).
    /// </summary>
    public static Result<string, GitError> Create(GitRepository repo, string parent, IReadOnlyDictionary<string, byte[]> files,
        string message, GitIdentity identity, DateTimeOffset when, IReadOnlyCollection<string>? removed = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(identity);
        removed ??= [];
        if ((GitNames.CheckSha(parent, "parent") ?? CheckPaths(files.Keys) ?? CheckPaths(removed)) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(parent) is not { } p)
                return new GitError(GitCodes.NotFound, "the parent is not a commit in this repository");
            var signature = identity.ToSignature(when);
            var commit = repo.Repo.ObjectDatabase.CreateCommit(signature, signature, message, Tree(repo, p, files, removed), [p], prettifyMessage: false);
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
        if ((GitNames.CheckSha(commit, "commit") ?? CheckPaths(files.Keys)) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } c)
                return new GitError(GitCodes.NotFound, "not a commit in this repository");
            var parents = c.Parents.ToList();
            return Result.Ok<bool, GitError>(parents.Count == 1 && Tree(repo, parents[0], files, []).Id == c.Tree.Id);
        });
    }

    /// <summary>M3-33: true when <paramref name="commit"/>'s tree already has <paramref name="files"/> and none of <paramref name="removed"/>.</summary>
    public static Result<bool, GitError> Holds(GitRepository repo, string commit, IReadOnlyDictionary<string, byte[]> files, IReadOnlyCollection<string> removed)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(removed);
        if ((GitNames.CheckSha(commit, "commit") ?? CheckPaths(files.Keys) ?? CheckPaths(removed)) is { } invalid)
            return invalid;
        return GitBoundary.Run(() => repo.Repo.Lookup<Commit>(commit) is { } c
            ? Result.Ok<bool, GitError>(Tree(repo, c, files, removed).Id == c.Tree.Id)
            : new GitError(GitCodes.NotFound, "not a commit in this repository"));
    }

    /// <summary>M3-33: the names of the files directly in <paramref name="folder"/> of <paramref name="commit"/>'s tree (none when it is absent).</summary>
    public static Result<IReadOnlyList<string>, GitError> FileNames(GitRepository repo, string commit, string folder)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(commit, "commit") ?? CheckPaths([folder])) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } c)
                return new GitError(GitCodes.NotFound, "not a commit in this repository");
            IReadOnlyList<string> names = c[folder]?.Target is Tree tree
                ? [.. tree.Where(e => e.TargetType == TreeEntryTargetType.Blob).Select(e => e.Name).Order(StringComparer.Ordinal)]
                : [];
            return Result.Ok<IReadOnlyList<string>, GitError>(names);
        });
    }

    private static Tree Tree(GitRepository repo, Commit parent, IReadOnlyDictionary<string, byte[]> files, IReadOnlyCollection<string> removed)
    {
        var odb = repo.Repo.ObjectDatabase;
        var td = TreeDefinition.From(parent.Tree);
        foreach (var path in removed.Order(StringComparer.Ordinal))
            td.Remove(path);
        foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            td.Add(path, odb.CreateBlob(new MemoryStream(content, writable: false)), Mode.NonExecutableFile);
        return odb.CreateTree(td);
    }

    private static GitError? CheckPaths(IEnumerable<string> paths) =>
        paths.FirstOrDefault(path => string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)
            || path.Split('/').Any(p => p is "" or "." or ".." || p.Equals(".git", StringComparison.OrdinalIgnoreCase))) is { } bad
            ? new GitError(GitCodes.InvalidArgument, $"invalid tree path: '{bad}'")
            : null;
}
