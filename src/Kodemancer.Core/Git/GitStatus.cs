using Kodemancer.Core.Models;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>How a path differs from HEAD (index side) or from the index (working-tree side).</summary>
public enum GitChangeKind
{
    Added,
    Modified,
    Deleted,
    Renamed,
    TypeChanged,
    Untracked,
    Conflicted,
}

/// <summary>
/// One status change. <see cref="OldPath"/> is set for renames: both sides count (DLV-088).
/// <see cref="Staged"/> is true for an index (HEAD to index) change, false for a working-tree change.
/// </summary>
public sealed record GitChange(GitChangeKind Kind, string Path, string? OldPath, bool Staged)
{
    /// <summary>Every path this change touches: the path and, for a rename, its source too.</summary>
    public IEnumerable<string> Paths => OldPath is null ? [Path] : [OldPath, Path];
}

/// <summary>
/// Working-tree status, byte-exact and rename-aware (DLV-088). libgit2 hands paths over as raw entries
/// (no porcelain text to parse or trim), renames are detected in the index and the working tree, and
/// untracked files are listed one by one, never folded into their folder. A nested repository is not
/// descended into: it shows as one untracked folder entry ending in <c>/</c> (DLV-085).
/// </summary>
public static class GitStatus
{
    public static Result<IReadOnlyList<GitChange>, GitError> Read(GitRepository repo)
    {
        ArgumentNullException.ThrowIfNull(repo);
        var options = new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = false,
            DetectRenamesInIndex = true,
            DetectRenamesInWorkDir = true,
            DisablePathSpecMatch = true,
            // DLV-085: never open a submodule's repository; staging never changes gitlinks, so they cannot be dirt we made.
            ExcludeSubmodules = true,
        };
        return GitBoundary.Run(() =>
        {
            var changes = new List<GitChange>();
            foreach (var entry in repo.Repo.RetrieveStatus(options))
                AddChanges(entry, changes);
            return Result.Ok<IReadOnlyList<GitChange>, GitError>(changes);
        });
    }

    /// <summary>
    /// True when nothing changed outside <paramref name="ignoredFolder"/> (for example <c>.kodemancer/</c>).
    /// A rename counts as dirt unless both its source and destination are inside the folder (DLV-088).
    /// Paths compare case-insensitively only where the file system does (DLV-089): Windows yes, elsewhere ordinal.
    /// </summary>
    public static bool IsCleanExcept(IEnumerable<GitChange> changes, string ignoredFolder)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentException.ThrowIfNullOrWhiteSpace(ignoredFolder);
        var prefix = ignoredFolder.TrimEnd('/') + "/";
        return changes.All(c => c.Paths.All(p => p.StartsWith(prefix, GitNames.PathComparison)));
    }

    /// <summary>True when <paramref name="path"/> (repository-relative, <c>/</c>-separated) is ignored by the checkout's ignore rules.</summary>
    public static Result<bool, GitError> IsIgnored(GitRepository repo, string path)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return GitBoundary.Run(() => Result.Ok<bool, GitError>(repo.Repo.Ignore.IsPathIgnored(path)));
    }

    /// <summary>
    /// True when <paramref name="path"/> (repository-relative, <c>/</c>-separated) is in the checkout's index, as a file
    /// or as a folder holding tracked files.
    /// </summary>
    public static Result<bool, GitError> IsTracked(GitRepository repo, string path)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var folder = path.TrimEnd('/') + "/";
        return GitBoundary.Run(() => Result.Ok<bool, GitError>(repo.Repo.Index[path] is not null
            || repo.Repo.Index.Any(e => e.Path.Replace('\\', '/').StartsWith(folder, GitNames.PathComparison))));
    }

    private static void AddChanges(StatusEntry entry, List<GitChange> changes)
    {
        var s = entry.State;
        var path = entry.FilePath;
        if (s.HasFlag(FileStatus.Conflicted))
        {
            changes.Add(new GitChange(GitChangeKind.Conflicted, path, null, Staged: true));
            return;
        }

        if (s.HasFlag(FileStatus.RenamedInIndex))
            changes.Add(new GitChange(GitChangeKind.Renamed, entry.HeadToIndexRenameDetails.NewFilePath,
                entry.HeadToIndexRenameDetails.OldFilePath, Staged: true));
        else if (IndexKind(s) is { } staged)
            changes.Add(new GitChange(staged, path, null, Staged: true));

        if (s.HasFlag(FileStatus.RenamedInWorkdir))
            changes.Add(new GitChange(GitChangeKind.Renamed, entry.IndexToWorkDirRenameDetails.NewFilePath,
                entry.IndexToWorkDirRenameDetails.OldFilePath, Staged: false));
        else if (WorkdirKind(s) is { } unstaged)
            changes.Add(new GitChange(unstaged, path, null, Staged: false));
    }

    private static GitChangeKind? IndexKind(FileStatus s) =>
        s.HasFlag(FileStatus.NewInIndex) ? GitChangeKind.Added
        : s.HasFlag(FileStatus.ModifiedInIndex) ? GitChangeKind.Modified
        : s.HasFlag(FileStatus.DeletedFromIndex) ? GitChangeKind.Deleted
        : s.HasFlag(FileStatus.TypeChangeInIndex) ? GitChangeKind.TypeChanged
        : null;

    private static GitChangeKind? WorkdirKind(FileStatus s) =>
        s.HasFlag(FileStatus.NewInWorkdir) ? GitChangeKind.Untracked
        : s.HasFlag(FileStatus.ModifiedInWorkdir) ? GitChangeKind.Modified
        : s.HasFlag(FileStatus.DeletedFromWorkdir) ? GitChangeKind.Deleted
        : s.HasFlag(FileStatus.TypeChangeInWorkdir) ? GitChangeKind.TypeChanged
        : null;
}
