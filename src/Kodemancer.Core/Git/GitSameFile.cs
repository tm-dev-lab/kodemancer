using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>One file as a commit holds it: its bytes and its blob id.</summary>
public sealed record CommittedFile(byte[] Bytes, string Blob);

/// <summary>
/// M3-39: the Git side of "you and the AI changed the same file". Everything happens in the object database (no index, no
/// working tree, no hook, nothing signed); the caller moves the feature's branch with <see cref="GitRefs.AdvanceFromExpected"/>.
/// Nothing is pushed, rewritten or forced, and the person's branch is never written here.
/// </summary>
public static class GitSameFile
{
    /// <summary>The file at <paramref name="path"/> in <paramref name="commit"/>, or null when the commit has no file there.</summary>
    public static Result<CommittedFile?, GitError> Read(GitRepository repo, string commit, string path)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(commit, "commit") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Commit>(commit) is not { } c)
                return new GitError(GitCodes.NotFound, "not a commit in this repository");
            if (c[path] is not { TargetType: TreeEntryTargetType.Blob } entry)
                return Result.Ok<CommittedFile?, GitError>(null);
            var blob = (Blob)entry.Target;
            using var stream = blob.GetContentStream();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return Result.Ok<CommittedFile?, GitError>(new CommittedFile(copy.ToArray(), blob.Sha));
        });
    }

    /// <summary>The merge base of two commits; null when they share no history.</summary>
    public static Result<string?, GitError> MergeBase(GitRepository repo, string a, string b)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if ((GitNames.CheckSha(a, "a") ?? GitNames.CheckSha(b, "b")) is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
            repo.Repo.Lookup<Commit>(a) is { } ca && repo.Repo.Lookup<Commit>(b) is { } cb
                ? Result.Ok<string?, GitError>(repo.Repo.ObjectDatabase.FindMergeBase(ca, cb)?.Sha)
                : new GitError(GitCodes.NotFound, "a side is not a commit in this repository"));
    }

    /// <summary>
    /// Stores <paramref name="bytes"/> as the blob Git would store for <paramref name="path"/> when the person adds it: the
    /// repository's own clean filters apply (line endings per <c>core.autocrlf</c> and <c>.gitattributes</c>). Returns the blob id.
    /// </summary>
    public static Result<string, GitError> Store(GitRepository repo, string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(bytes);
        return GitBoundary.Run(() =>
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var blob = repo.WorkingDirectory is null
                ? repo.Repo.ObjectDatabase.CreateBlob(stream)
                : repo.Repo.ObjectDatabase.CreateBlob(stream, path);
            return Result.Ok<string, GitError>(blob.Sha);
        });
    }

    /// <summary>The bytes of a stored blob.</summary>
    public static Result<byte[], GitError> Bytes(GitRepository repo, string blob)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (GitNames.CheckSha(blob, "blob") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (repo.Repo.Lookup<Blob>(blob) is not { } b)
                return new GitError(GitCodes.NotFound, "not a blob in this repository");
            using var stream = b.GetContentStream();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return Result.Ok<byte[], GitError>(copy.ToArray());
        });
    }

    /// <summary>
    /// A plain 3-way text merge of one file (Git's own, as <c>git merge-file</c>): the merged blob id when both changes fit
    /// together, null when they conflict. <paramref name="baseBlob"/> null: both sides added the file.
    /// </summary>
    public static Result<string?, GitError> MergeFile(GitRepository repo, string path, string? baseBlob, string mineBlob, string aiBlob)
    {
        ArgumentNullException.ThrowIfNull(repo);
        return GitBoundary.Run(() =>
        {
            var odb = repo.Repo.ObjectDatabase;
            var sig = new Signature("kodemancer", "kodemancer@localhost", DateTimeOffset.UnixEpoch);
            Commit Make(string? blob, Commit[] parents)
            {
                var td = new TreeDefinition();
                if (blob is not null)
                    td.Add(path, new ObjectId(blob), Mode.NonExecutableFile);
                return odb.CreateCommit(sig, sig, "side\n", odb.CreateTree(td), parents, prettifyMessage: false);
            }
            var root = Make(baseBlob, []);
            var ai = Make(aiBlob, [root]);
            var mine = Make(mineBlob, [root]);
            var merged = odb.MergeCommits(ai, mine, new MergeTreeOptions { FailOnConflict = false });
            if (merged.Status != MergeTreeStatus.Succeeded || merged.Tree[path] is not { TargetType: TreeEntryTargetType.Blob } entry)
                return Result.Ok<string?, GitError>(null);
            return Result.Ok<string?, GitError>(entry.Target.Sha);
        });
    }

    /// <summary>
    /// The commit an answer makes on the feature's branch: <paramref name="tip"/>'s tree with <paramref name="files"/> set (a null
    /// blob removes the file); with <paramref name="theirs"/>, a merge commit whose second parent is the person's branch, every
    /// other path merged as Git merges it, and the answered paths exactly as given. The message is stored as given.
    /// </summary>
    public static Result<string, GitError> Commit(GitRepository repo, string tip, string? theirs, IReadOnlyDictionary<string, string?> files, string message,
        GitIdentity identity, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(identity);
        if ((GitNames.CheckSha(tip, "tip") ?? (theirs is null ? null : GitNames.CheckSha(theirs, "theirs"))) is { } invalid)
            return invalid;
        if (string.IsNullOrWhiteSpace(message))
            return new GitError(GitCodes.InvalidArgument, "empty commit message");
        return GitBoundary.Run(() =>
        {
            var odb = repo.Repo.ObjectDatabase;
            if (repo.Repo.Lookup<Commit>(tip) is not { } ours)
                return new GitError(GitCodes.NotFound, "the feature's tip is not a commit in this repository");
            Commit? other = null;
            Tree start = ours.Tree;
            if (theirs is not null)
            {
                if ((other = repo.Repo.Lookup<Commit>(theirs)) is null)
                    return new GitError(GitCodes.NotFound, "the person's tip is not a commit in this repository");
                // Review F-05: the answer settles its own paths, whatever kind of clash they hold (both edited, one side deleted, binary):
                // both sides are given the answered version first (two dangling commits, nothing referenced), so Git merges only the
                // rest; a conflict outside the answered paths still stops.
                var sig = new Signature("kodemancer", "kodemancer@localhost", DateTimeOffset.UnixEpoch);
                Commit Settled(Commit side) =>
                    odb.CreateCommit(sig, sig, "answer\n", odb.CreateTree(With(TreeDefinition.From(side.Tree))), [side], prettifyMessage: false);
                TreeDefinition With(TreeDefinition td)
                {
                    foreach (var (path, blob) in files)
                    {
                        if (blob is null)
                            td.Remove(path);
                        else
                            td.Add(path, new ObjectId(blob), ModeOf(ours, other, path)); // one mode on both sides: no mode clash
                    }
                    return td;
                }
                var merged = odb.MergeCommits(Settled(ours), Settled(other), new MergeTreeOptions { FailOnConflict = false, FindRenames = false });
                if (merged.Status != MergeTreeStatus.Succeeded)
                {
                    var paths = merged.Conflicts?.Select(c => (c.Ours ?? c.Theirs ?? c.Ancestor)?.Path).OfType<string>()
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [];
                    return new GitError(GitCodes.Conflict, $"bringing {theirs[..8]} into {tip[..8]} conflicts outside the answered files", paths);
                }
                start = merged.Tree;
            }
            var td = TreeDefinition.From(start);
            foreach (var (path, blob) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                if (blob is null)
                    td.Remove(path);
                else
                    td.Add(path, new ObjectId(blob), ModeOf(ours, other, path));
            }
            var signature = identity.ToSignature(when);
            Commit[] parents = other is null ? [ours] : [ours, other];
            var commit = odb.CreateCommit(signature, signature, message, odb.CreateTree(td), parents, prettifyMessage: false);
            return Result.Ok<string, GitError>(commit.Sha);
        });
    }

    /// <summary>The file mode a side already gives the path (an executable stays executable), else a plain file.</summary>
    private static Mode ModeOf(Commit ours, Commit? other, string path) =>
        ours[path] is { TargetType: TreeEntryTargetType.Blob } o ? o.Mode
        : other?[path] is { TargetType: TreeEntryTargetType.Blob } t ? t.Mode
        : Mode.NonExecutableFile;

    /// <summary>True when either version looks binary to Git: a NUL byte in the first 8,000 bytes.</summary>
    public static bool IsBinary(byte[]? bytes) => bytes is not null && bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).Contains((byte)0);
}
