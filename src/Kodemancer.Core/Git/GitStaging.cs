using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>What <see cref="GitStaging.StageAll"/> did: the paths written to the index and the nested repositories moved out.</summary>
public sealed record StageResult(IReadOnlyList<string> StagedPaths, IReadOnlyList<string> DetachedRepositories);

/// <summary>
/// The ONLY broad-staging entry point in the codebase (DLV-086, held by an architecture test): the
/// equivalent of <c>git add -A</c> on one working directory, made safe:
/// <list type="number">
/// <item>nested repositories (an untracked folder with its own <c>.git</c>) are detached first by moving that
/// <c>.git</c> out, never following links (DLV-085 b/c); <c>Stage</c> would otherwise throw <c>invalid path</c>
/// or record a gitlink;</item>
/// <item>each changed path is added or removed literally (no pathspec, DLV-087), skipping existing
/// submodules and the app's <c>.kodemancer/state/</c> and <c>.kodemancer/logs/</c> (ignored in code too,
/// since <c>.kodemancer/.gitignore</c> may be missing);</item>
/// <item>the resulting index is verified before it is written: no new or changed gitlink and nothing new
/// under the excluded folders, whatever LibGit2Sharp did (DLV-085 a).</item>
/// </list>
/// A held or stale <c>index.lock</c> gives <see cref="GitCodes.Locked"/>.
/// </summary>
public static class GitStaging
{
    /// <summary>Folders never staged (<c>.kodemancer/.gitignore</c> lists them too, plus <c>specs/</c> for the untracked spec copies, M2-19).</summary>
    public static readonly IReadOnlyList<string> ExcludedFolders = [".kodemancer/state/", ".kodemancer/logs/"];

    /// <summary>Nested-repository rounds before giving up: each round detaches one nesting level.</summary>
    public const int MaxDetachRounds = 16;

    /// <summary>Folder under the repository's Git dir (a worktree's admin dir) that receives detached <c>.git</c> folders.</summary>
    public const string DetachFolder = "kodemancer-nested";

    /// <summary>
    /// Stages every change in <paramref name="workingDirectory"/>. Nested <c>.git</c> folders are moved under
    /// <c>&lt;Git dir&gt;/kodemancer-nested/</c>: derived from the repository, so they can never become content.
    /// </summary>
    public static Result<StageResult, GitError> StageAll(string workingDirectory) => StageAll(workingDirectory, Directory.Move);

    /// <summary><paramref name="moveDirectory"/> is injectable so tests can force the cross-volume fallback (<see cref="CrossVolumeMove"/>).</summary>
    internal static Result<StageResult, GitError> StageAll(string workingDirectory, Action<string, string> moveDirectory)
    {
        // A private Repository: if anything fails, the in-memory index is dropped with it, never written.
        var opened = GitRepository.Open(workingDirectory);
        if (!opened.TryGetValue(out var repo))
            return opened.Error;
        using (repo)
        {
            if (repo.WorkingDirectory is not { } root)
                return new GitError(GitCodes.InvalidArgument, "a bare repository has no working directory");
            return GitBoundary.Run(() => Stage(repo.Repo, root, Path.Combine(repo.GitDir, DetachFolder), moveDirectory));
        }
    }

    private static Result<StageResult, GitError> Stage(Repository repo, string root, string detachRoot, Action<string, string> moveDirectory)
    {
        // DLV-085 b: detaching a level can reveal the next one (gen/.git hides gen/vendor/.git), so repeat.
        var detached = new List<string>();
        List<StatusEntry> entries;
        for (var round = 0; ; round++)
        {
            entries = Changed(repo).ToList();
            var nested = entries.Where(e => !IsExcluded(e.FilePath) && IsNestedRepository(root, e.FilePath)).Select(e => e.FilePath)
                .DistinctBy(p => p.TrimEnd('/'), StringComparer.Ordinal).ToList(); // a file turned repo shows as "gen" and "gen/"
            if (nested.Count == 0)
                break;
            if (round == MaxDetachRounds)
                return new GitError(GitCodes.NestedRepoDetachFailed, $"nested repositories deeper than {MaxDetachRounds} levels", nested);
            foreach (var folder in nested)
            {
                if (Detach(root, folder, detachRoot, moveDirectory) is { } failure)
                    return failure;
                detached.Add(folder);
            }
        }

        // Removals first, so a path that turned from folder into file (or back) never meets its old entries.
        var changes = entries.Where(e => !IsExcluded(e.FilePath)).Select(e => e.FilePath).ToList();
        var removals = changes.Where(p => !IsStageableFile(Path.Combine(root, p))).ToList();
        foreach (var path in removals)
            repo.Index.Remove(path);
        foreach (var path in changes.Except(removals, StringComparer.Ordinal))
            repo.Index.Add(path);

        if (Verify(repo) is { } forbidden)
            return forbidden;
        repo.Index.Write();
        return new StageResult(changes, detached);
    }

    /// <summary>
    /// An untracked folder entry (<c>gen/</c>), or a tracked path that is now a real folder holding a <c>.git</c>
    /// (a file replaced by a generated project): both hide a repository that must be detached.
    /// </summary>
    private static bool IsNestedRepository(string root, string path)
    {
        if (path.EndsWith('/'))
            return true;
        var full = Path.Combine(root, path);
        return Directory.Exists(full) && !IsLink(full) && Exists(Path.Combine(full, ".git"));
    }

    /// <summary>
    /// Added to the index when it is a file or a link (a link is staged as a link, never followed); a missing
    /// path or a real folder is removed: the folder's own files arrive as separate untracked entries.
    /// </summary>
    private static bool IsStageableFile(string full) => File.Exists(full) || IsLink(full);

    /// <summary>Paths that differ between the index and the working tree; existing submodules are left alone (DLV-085 a).</summary>
    private static IEnumerable<StatusEntry> Changed(Repository repo)
    {
        const FileStatus workdir = FileStatus.NewInWorkdir | FileStatus.ModifiedInWorkdir | FileStatus.DeletedFromWorkdir
                                   | FileStatus.TypeChangeInWorkdir | FileStatus.RenamedInWorkdir | FileStatus.Conflicted;
        var options = new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = false,
            ExcludeSubmodules = true,
            DetectRenamesInIndex = false,
            DetectRenamesInWorkDir = false,
            DisablePathSpecMatch = true,
        };
        return repo.RetrieveStatus(options).Where(e => (e.State & workdir) != 0);
    }

    /// <summary>Moves <c>&lt;folder&gt;/.git</c> under <paramref name="detachRoot"/>, refusing any link on the way (DLV-085 b/c).</summary>
    internal static GitError? Detach(string root, string folder, string detachRoot, Action<string, string> moveDirectory)
    {
        var current = Path.TrimEndingDirectorySeparator(root);
        foreach (var part in folder.TrimEnd('/').Split('/'))
        {
            current = Path.Combine(current, part);
            if (IsLink(current))
                return new GitError(GitCodes.NestedRepoDetachFailed, "a folder on the way to a nested repository is a link", [folder]);
        }

        var dotGit = Path.Combine(current, ".git");
        if (IsLink(dotGit))
            return new GitError(GitCodes.NestedRepoDetachFailed, "the nested .git is a link", [folder]);
        try
        {
            var name = folder.TrimEnd('/').Replace('/', '_');
            var target = Path.Combine(detachRoot, name);
            for (var n = 2; Exists(target); n++)
                target = Path.Combine(detachRoot, $"{name}~{n}");
            Directory.CreateDirectory(detachRoot);
            if (Directory.Exists(dotGit))
                CrossVolumeMove.Move(dotGit, target, moveDirectory); // copy-then-delete across volumes
            else if (File.Exists(dotGit))
                File.Move(dotGit, target); // a gitfile (`gitdir: ...`), as a linked worktree or submodule has
            else
                return new GitError(GitCodes.NestedRepoDetachFailed, "an untracked folder entry without a .git", [folder]);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GitError(GitCodes.NestedRepoDetachFailed, ex.Message, [folder]);
        }
    }

    /// <summary>Refuses an index with a new or changed gitlink, or a change under the excluded folders, before it is written.</summary>
    private static GitError? Verify(Repository repo)
    {
        var head = repo.Head.Tip?.Tree;
        var bad = new List<string>();
        foreach (var entry in repo.Index)
        {
            if (entry.Mode != Mode.GitLink && !IsExcluded(entry.Path))
                continue;
            var before = head?[entry.Path];
            if (before is null || before.Mode != entry.Mode || before.Target.Id != entry.Id)
                bad.Add(entry.Path);
        }

        return bad.Count == 0 ? null : new GitError(GitCodes.ForbiddenIndexEntry, "staging would add a gitlink or a state/log file", bad);
    }

    private static bool IsExcluded(string path) =>
        ExcludedFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    private static bool Exists(string path)
    {
        var info = new FileInfo(path);
        return info.Exists || info.LinkTarget is not null || Directory.Exists(path);
    }

    private static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget is not null
               || ((info.Exists || Directory.Exists(path)) && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    /// <summary>
    /// M3-39 review F-01: one index entry, literally (no pathspec, DLV-087): set to <paramref name="blob"/> with <paramref name="mode"/>,
    /// or removed when <paramref name="blob"/> is null, then the index written. Never broad: one named path, for a file the caller has
    /// just written (or removed) in the working folder from the same blob. Lives here so every index write by path stays in this file
    /// (DLV-086's lock test).
    /// </summary>
    internal static void SetEntry(Repository repo, string path, Blob? blob, Mode mode)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (blob is not null)
            repo.Index.Add(blob, path, mode);
        else if (repo.Index[path] is not null)
            repo.Index.Remove(path);
        else
            return;
        repo.Index.Write();
    }
}
