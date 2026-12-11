using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>Why a checked-out branch is not advanced even though nothing of the user's is in the way (M2-25).</summary>
public enum AdvanceDoubt
{
    /// <summary>The checkout's HEAD no longer names the branch at the expected commit.</summary>
    HeadElsewhere,

    /// <summary>The diff changes a gitlink: libgit2 would not update the submodule's files, git's merge leaves that to the user.</summary>
    Submodule,

    /// <summary>A sparse checkout: libgit2 ignores the sparse patterns and would write excluded files.</summary>
    Sparse,

    /// <summary>
    /// <c>index.lock</c> is held: another git command is at work, and libgit2 would write the files before it fails on the
    /// index (measured), where git takes the lock first and writes nothing.
    /// </summary>
    IndexLocked,

    /// <summary>
    /// A <c>filter=</c> attribute (Git LFS and the like) or a <c>working-tree-encoding=</c> one: libgit2 applies neither, git's
    /// own merge would.
    /// </summary>
    Filter,

    /// <summary>An index entry flagged assume-unchanged, skip-worktree or intent-to-add: git treats those paths specially, libgit2 does not.</summary>
    IndexFlags,
}

/// <summary>
/// The facts of a checkout about to be fast-forwarded. <see cref="Paths"/> are the paths the diff from the old tip to the
/// new one touches (both sides, no rename detection). <see cref="InTheWay"/> lists what the existing untracked-copy check
/// (M2-19 F-01) cannot see: a non-tracked file or link where the new tip needs a folder, and a tracked folder the new tip
/// turns into a file that still holds untracked or ignored files. <see cref="Applied"/>: the files and index already hold
/// the new tip (an earlier advance stopped before the ref moved), so only the ref is left to move.
/// </summary>
public sealed record AdvanceCheck(IReadOnlyList<string> Paths, AdvanceDoubt? Doubt, string? Operation, int TrackedChanges, IReadOnlyList<string> InTheWay)
{
    public bool Applied { get; init; }

    /// <summary>M3-39: the checkout's status (tracked and untracked changes), so the caller can tell the person's changes path by path.</summary>
    public IReadOnlyList<GitChange> Changes { get; init; } = [];

    /// <summary>
    /// M3-39: the diff paths whose index entry already is the new tip's (or absent where the tip has none) and whose working file has
    /// no change against it: an earlier advance already wrote them, path by path (a person's unrelated change no longer hides it).
    /// </summary>
    public IReadOnlySet<string> AtTip { get; init; } = new HashSet<string>();

    /// <summary>M3-39: every path in the checkout's index, so an untracked file that status does not list is known to be ignored.</summary>
    public IReadOnlySet<string> Indexed { get; init; } = new HashSet<string>();
}

/// <summary>
/// M2-25 (O4): fast-forward the files of a checkout whose HEAD names the branch, like <c>git merge --ff-only</c>: check
/// first, then a safe checkout of only the changed paths (never Force), then the caller moves the ref by CAS. Never reads
/// the config property (M2-01 trap) and never writes the index by path (DLV-086): the checkout updates the index itself, with the
/// repository's own filters (<c>core.autocrlf</c>, <c>.gitattributes</c>), as <c>git checkout</c> does.
/// </summary>
public static class GitCheckoutAdvance
{
    public static Result<AdvanceCheck, GitError> Check(GitRepository checkout, string headRef, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        if ((GitNames.CheckRef(headRef) ?? GitNames.CheckSha(from, "from") ?? GitNames.CheckSha(to, "to")) is { } invalid)
            return invalid;
        if (checkout.WorkingDirectory is not { } root)
            return new GitError(GitCodes.InvalidArgument, "a bare repository has no checkout");
        var status = GitStatus.Read(checkout);
        if (!status.TryGetValue(out var changes))
            return status.Error;
        var (rc, flagged, attributesFile, message) = NativeGit.IndexFlagsAndAttributes(root);
        if (rc != NativeGit.Ok)
            return new GitError(GitCodes.GitFailed, $"libgit2 {rc}: {message}");
        return GitBoundary.Run(() =>
        {
            var repo = checkout.Repo;
            var none = new AdvanceCheck([], null, null, 0, []);
            if (repo.Info.IsHeadDetached || repo.Head.CanonicalName != headRef || repo.Head.Tip?.Sha != from)
                return none with { Doubt = AdvanceDoubt.HeadElsewhere };
            if (repo.Lookup<Commit>(from) is not { } old || repo.Lookup<Commit>(to) is not { } tip)
                return new GitError(GitCodes.NotFound, "a commit is missing");
            // Exact pairs only: Similarity.None also keeps diff.renames (config) out of it.
            var diff = repo.Diff.Compare<TreeChanges>(old.Tree, tip.Tree, new CompareOptions { Similarity = SimilarityOptions.None });
            // LibGit2Sharp gives native separators (\\ on Windows); every caller compares /-separated paths (CI, Windows).
            var paths = diff.SelectMany(c => new[] { c.OldPath, c.Path }).Select(Slash).Distinct(StringComparer.Ordinal).ToList();
            var doubt = diff.Any(c => c.Mode == Mode.GitLink || c.OldMode == Mode.GitLink) ? AdvanceDoubt.Submodule
                : File.Exists(Path.Combine(checkout.GitDir, "info", "sparse-checkout")) ? AdvanceDoubt.Sparse
                : File.Exists(Path.Combine(checkout.GitDir, "index.lock")) ? AdvanceDoubt.IndexLocked
                : flagged is not null ? AdvanceDoubt.IndexFlags
                : (AdvanceDoubt?)null;
            var comparer = StringComparer.FromComparison(GitNames.PathComparison);
            var tracked = changes.Where(c => c.Kind != GitChangeKind.Untracked).ToList();
            // Resume: only staged changes, all on diff paths, and the index already at the tip on every diff path.
            var applied = tracked.Count > 0 && tracked.All(c => c.Staged && c.Paths.All(p => paths.Contains(Slash(p), comparer)))
                && paths.All(p => IndexAtTip(repo, tip, p));
            var indexed = repo.Index.Select(e => e.Path.Replace('\\', '/')).ToHashSet(comparer);
            var written = diff.Where(c => c.Status != ChangeKind.Deleted).Select(c => c.Path.Replace('\\', '/'));
            try
            {
                var global = attributesFile is null ? null : Path.GetFullPath(attributesFile, root);
                doubt ??= HasFilter(checkout, global, old, tip) ? AdvanceDoubt.Filter : null;
                var unstaged = changes.Where(c => !c.Staged).SelectMany(c => c.Paths).Select(Slash).ToHashSet(comparer);
                var atTip = paths.Where(p => !unstaged.Contains(p) && IndexAtTip(repo, tip, p)
                    && (tip[p] is not null || !File.Exists(Path.Combine(root, p)))).ToHashSet(comparer);
                return Result.Ok<AdvanceCheck, GitError>(new AdvanceCheck(paths, doubt, Operation(repo.Info.CurrentOperation), applied ? 0 : tracked.Count,
                    InTheWay(root, written, indexed))
                {
                    Applied = applied, AtTip = atTip, Indexed = indexed,
                    Changes = [.. changes.Select(c => c with { Path = Slash(c.Path), OldPath = c.OldPath is null ? null : Slash(c.OldPath) })],
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new GitError(GitCodes.GitFailed, ex.Message);
            }
        });
    }

    /// <summary>
    /// Brings <paramref name="paths"/> from HEAD's tree to <paramref name="to"/>'s, in the working tree and the index, without
    /// touching HEAD. Safe mode (<see cref="CheckoutModifiers.None"/>): libgit2 checks every path before it writes and
    /// refuses a modified tracked file or a plain untracked one; ignored files are the caller's check. Paths outside the diff
    /// cannot change even if libgit2 reads a name as a pattern: HEAD and the new tip agree there, so safe mode has nothing to do.
    /// M3-39 review F-01 (DLV-087): callers pass only <see cref="IsLiteral"/> names here; any other name goes through <see cref="Replace"/>.
    /// </summary>
    public static Result<int, GitError> Apply(GitRepository checkout, string to, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        ArgumentNullException.ThrowIfNull(paths);
        if (GitNames.CheckSha(to, "to") is { } invalid)
            return invalid;
        return GitBoundary.Run(() =>
        {
            if (checkout.Repo.Lookup<Commit>(to) is not { } tip)
                return new GitError(GitCodes.NotFound, "the new tip is missing");
            if (paths.Count > 0)
                checkout.Repo.Checkout(tip.Tree, paths, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.None });
            return Result.Ok<int, GitError>(paths.Count);
        });
    }

    /// <summary>
    /// M3-39: writes each path of <paramref name="expected"/> as <paramref name="to"/> holds it, over what the working folder holds there,
    /// for files whose every version the caller has backed up and checked first (the person's answer to "you and the AI changed the
    /// same file", an ignored file that never counts as their change, or a name a pathspec would read as a pattern). Review F-01: path
    /// by path and literally, never a pathspec checkout (libgit2 reads <c>a[b].txt</c> as a pattern that also matches <c>ab.txt</c>):
    /// the file is written only while it still has the SHA-256 the plan was made for (<see cref="Absent"/>: no file), with the
    /// repository's own smudge filters (line endings), then its index entry is set to the tip's blob (or removed). Never any other path.
    /// </summary>
    public static Result<int, GitError> Replace(GitRepository checkout, string to, IReadOnlyDictionary<string, string> expected)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        ArgumentNullException.ThrowIfNull(expected);
        if (GitNames.CheckSha(to, "to") is { } invalid)
            return invalid;
        if (checkout.WorkingDirectory is not { } root)
            return new GitError(GitCodes.InvalidArgument, "a bare repository has no checkout");
        return GitBoundary.Run(() =>
        {
            var repo = checkout.Repo;
            if (repo.Lookup<Commit>(to) is not { } tip)
                return new GitError(GitCodes.NotFound, "the new tip is missing");
            foreach (var (path, sha) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (Delivery.FileBackups.Target(root, path) is not { } full)
                    return new GitError(GitCodes.InvalidArgument, $"'{path}' is not a plain path inside the checkout");
                var entry = tip[path];
                if (entry is not null && (entry.TargetType != TreeEntryTargetType.Blob || entry.Mode == Mode.SymbolicLink))
                    return new GitError(GitCodes.InvalidArgument, $"{path} is not a plain file in the new tip");
                var now = Delivery.AtomicFile.Read(full);
                if (!now.TryGetValue(out var snap))
                    return new GitError(GitCodes.GitFailed, $"{path} cannot be read: {now.Error.Detail}");
                if ((snap.Exists ? snap.Hash : Absent) != sha)
                    return new GitError(GitCodes.GitFailed, $"{path} changed while it was being delivered");
                if (entry is null)
                {
                    if (snap.Exists)
                        File.Delete(full);
                    GitStaging.SetEntry(repo, path, null, Mode.Nonexistent); // by path, literally (DLV-087)
                    continue;
                }
                var blob = (Blob)entry.Target;
                byte[] bytes;
                using (var stream = blob.GetContentStream(new FilteringOptions(path)))
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    bytes = copy.ToArray();
                }
                var written = Delivery.AtomicFile.Write(full, bytes, snap.Exists ? snap.Hash : null);
                if (!written.IsSuccess)
                    return new GitError(GitCodes.GitFailed, $"{path} changed while it was being delivered ({written.Error.Detail})");
                if (entry.Mode == Mode.ExecutableFile && !OperatingSystem.IsWindows())
                    File.SetUnixFileMode(full, File.GetUnixFileMode(full) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                // The entry itself, never a pathspec (DLV-087), on disk before the next file: a kill leaves no written file unstaged.
                GitStaging.SetEntry(repo, path, blob, entry.Mode);
            }
            return Result.Ok<int, GitError>(expected.Count);
        });
    }

    /// <summary>The hash a plan gives a path with no file.</summary>
    public const string Absent = "-";

    /// <summary>
    /// True when libgit2 reads <paramref name="path"/> as itself in a pathspec: no wildcard (<c>* ? [ ]</c>), no escape (<c>\\</c>) and
    /// no leading magic (<c>! ^ :</c>). Any other path is written by <see cref="Replace"/>, never by a pathspec checkout (review F-01).
    /// </summary>
    public static bool IsLiteral(string path) =>
        !string.IsNullOrEmpty(path) && path.IndexOfAny(['*', '?', '[', ']', '\\']) < 0 && path[0] is not ('!' or '^' or ':');

    private static string Slash(string path) => path.Replace('\\', '/');

    /// <summary>M3-39: the bytes the checkout's index holds at <paramref name="path"/> (a staged version), or null when it holds none.</summary>
    public static Result<byte[]?, GitError> IndexBytes(GitRepository checkout, string path)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        return GitBoundary.Run(() =>
        {
            if (checkout.Repo.Index[path] is not { } entry || checkout.Repo.Lookup<Blob>(entry.Id) is not { } blob)
                return Result.Ok<byte[]?, GitError>(null);
            using var stream = blob.GetContentStream();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return Result.Ok<byte[]?, GitError>(copy.ToArray());
        });
    }

    /// <summary>M3-39: the blob id the checkout's index holds at <paramref name="path"/>, or null.</summary>
    public static Result<string?, GitError> IndexBlob(GitRepository checkout, string path)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        return GitBoundary.Run(() => Result.Ok<string?, GitError>(checkout.Repo.Index[path]?.Id.Sha));
    }

    /// <summary>The index entry at <paramref name="path"/> is the tip's blob (id and mode), or absent where the tip has none.</summary>
    private static bool IndexAtTip(Repository repo, Commit tip, string path)
    {
        var want = tip[path] is { TargetType: TreeEntryTargetType.Blob } e ? e : null;
        var have = repo.Index[path];
        return want is null ? have is null : have is not null && have.Id == want.Target.Id && (int)have.Mode == (int)want.Mode;
    }

    /// <summary>
    /// A <c>filter=</c> or <c>working-tree-encoding=</c> in any <c>.gitattributes</c> of either tree, in <c>info/attributes</c>
    /// of the repository, or in the <c>core.attributesFile</c> named by <paramref name="attributesFile"/>.
    /// </summary>
    private static bool HasFilter(GitRepository checkout, string? attributesFile, Commit old, Commit tip)
    {
        static bool Names(string text) =>
            text.Contains("filter=", StringComparison.Ordinal) || text.Contains("working-tree-encoding=", StringComparison.Ordinal);
        static bool FileNames(string? file) => file is not null && File.Exists(file) && Names(File.ReadAllText(file));
        var common = File.Exists(Path.Combine(checkout.GitDir, "commondir"))
            ? Path.GetFullPath(File.ReadAllText(Path.Combine(checkout.GitDir, "commondir")).Trim(), checkout.GitDir)
            : checkout.GitDir;
        return FileNames(Path.Combine(common, "info", "attributes")) || FileNames(attributesFile) || InTree(old.Tree) || InTree(tip.Tree);

        bool InTree(Tree tree) => tree.Any(e => e.Target switch
        {
            Tree sub => InTree(sub),
            Blob blob when e.Name == ".gitattributes" => Names(blob.GetContentText()),
            _ => false,
        });
    }

    /// <summary>Git's own name for an operation in progress, null when there is none.</summary>
    private static string? Operation(CurrentOperation op) => op switch
    {
        CurrentOperation.None => null,
        CurrentOperation.Merge => "merge",
        CurrentOperation.Revert or CurrentOperation.RevertSequence => "revert",
        CurrentOperation.CherryPick or CurrentOperation.CherryPickSequence => "cherry-pick",
        CurrentOperation.Bisect => "bisect",
        CurrentOperation.ApplyMailbox => "am",
        _ => "rebase",
    };

    private static List<string> InTheWay(string root, IEnumerable<string> written, HashSet<string> indexed)
    {
        var blocking = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in written)
        {
            // A non-tracked file or link where the new tip needs a folder: git refuses, libgit2 may delete an ignored one.
            var parts = path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var prefix = string.Join('/', parts[..i]);
                var at = Path.Combine(root, prefix);
                if ((File.Exists(at) || new FileInfo(at).LinkTarget is not null) && !indexed.Contains(prefix))
                    blocking.Add(prefix);
            }

            // A folder the new tip turns into a file: every file in it must be tracked (and so deleted by the diff).
            var full = Path.Combine(root, path);
            if (Directory.Exists(full) && new DirectoryInfo(full).LinkTarget is null)
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
                foreach (var entry in new DirectoryInfo(full).EnumerateFileSystemInfos("*", options))
                {
                    if (entry is DirectoryInfo { LinkTarget: null })
                        continue;
                    var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                    if (!indexed.Contains(relative))
                    {
                        blocking.Add(relative);
                        break;
                    }
                }
            }
        }
        return [.. blocking];
    }
}
