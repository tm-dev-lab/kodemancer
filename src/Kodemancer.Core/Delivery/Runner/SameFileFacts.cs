using Kodemancer.Core.Models;
using Kodemancer.Core.Git;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-39: what the run tells the hand-off about files both sides changed. <see cref="AskCommitted"/>: the feature has a final
/// check, so the person's own commits on their branch are asked about (and checked again once answered); without one the
/// hand-off stays as before (<c>base_moved</c>). <see cref="Resolved"/>: path to the SHA-256 of the person's working file the
/// answer was given for (<c>-</c>: absent), only where that version is backed up and verified. <see cref="Backup"/> saves and
/// verifies a version the delivery replaces without asking (an ignored or app-owned file, a staged copy); true when kept.
/// </summary>
public sealed record SameFileHandoff(bool AskCommitted)
{
    public IReadOnlyDictionary<string, string> Resolved { get; init; } = new Dictionary<string, string>();

    /// <summary>Saves and verifies a version the delivery replaces; the second argument is the folder it belongs in (null: the project's own).</summary>
    public Func<string, string?, byte[], BackupKind, bool>? Backup { get; init; }

    public Action<string>? CrashPoint { get; init; }
}

/// <summary>How the delivery treats each path the feature changes in a checked-out project folder (M3-39).</summary>
/// <param name="Apply">Paths written by the safe checkout (nothing of the person's there, or an ignored copy identical to the tip's).</param>
/// <param name="Replace">Paths written over what the folder holds, each with the SHA-256 it must still have (<c>-</c>: absent): answered, backed up.</param>
/// <param name="Asked">Files the person changed that the feature changes too: the question.</param>
/// <param name="NotBackedUp">Ignored or app-owned files that differ and could not be backed up: never overwritten.</param>
internal sealed record HandoffPlan(List<string> Apply, Dictionary<string, string> Replace, List<SameFileEntry> Asked, List<string> NotBackedUp);

/// <summary>M3-39: the same-file facts of a hand-off, for the person's uncommitted changes and for their own commits.</summary>
internal static class SameFileFacts
{
    public const string Absent = GitCheckoutAdvance.Absent;

    public static bool AppOwned(string path) => path.StartsWith(DeliveryPaths.FolderName + "/", StringComparison.Ordinal);

    /// <summary>
    /// (b) The files the person's commits since approval changed that the feature changed too, where the two versions differ (the
    /// same change on both sides is no collision). None when the branch can fast-forward, when its history was rewritten (the
    /// approval point is no longer in it: never guessed at) or when the two share no history. App-owned files never count.
    /// </summary>
    public static Result<IReadOnlyList<SameFileEntry>, GitError> Committed(GitRepository main, string baseSha, string current, string tip)
    {
        IReadOnlyList<SameFileEntry> none = [];
        if (current == tip)
            return Result.Ok<IReadOnlyList<SameFileEntry>, GitError>(none);
        var ff = GitBranches.IsAncestor(main, current, tip);
        if (!ff.TryGetValue(out var isFf))
            return ff.Error;
        if (isFf)
            return Result.Ok<IReadOnlyList<SameFileEntry>, GitError>(none);
        if (current != baseSha && GitBranches.IsAncestor(main, baseSha, current) is not { IsSuccess: true, Value: true })
            return Result.Ok<IReadOnlyList<SameFileEntry>, GitError>(none);
        var sides = GitMerge.ChangedOnBothSides(main, tip, current);
        if (!sides.TryGetValue(out var changed))
            return sides.Error;
        if (changed is not { } both)
            return Result.Ok<IReadOnlyList<SameFileEntry>, GitError>(none);
        var mergeBase = GitSameFile.MergeBase(main, tip, current);
        if (!mergeBase.TryGetValue(out var mb))
            return mergeBase.Error;
        // LibGit2Sharp gives native separators (\\ on Windows): every path here is /-separated.
        var theirs = both.Theirs.Select(Slash).Where(p => !AppOwned(p)).ToHashSet(StringComparer.Ordinal);
        var entries = new List<SameFileEntry>();
        foreach (var path in both.Ours.Select(Slash).Where(theirs.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var ai = GitSameFile.Read(main, tip, path);
            var mine = GitSameFile.Read(main, current, path);
            var origin = mb is null ? Result.Ok<CommittedFile?, GitError>(null) : GitSameFile.Read(main, mb, path);
            if (!ai.TryGetValue(out var a) || !mine.TryGetValue(out var m) || !origin.TryGetValue(out var o))
                return (ai.IsSuccess ? mine.IsSuccess ? origin.Error : mine.Error : ai.Error);
            if (a?.Blob == m?.Blob)
                continue;
            entries.Add(new SameFileEntry(path, Version(m), Version(a), Version(o)) { Binary = GitSameFile.IsBinary(m?.Bytes) || GitSameFile.IsBinary(a?.Bytes) });
        }
        return entries;
    }

    private static string Slash(string path) => path.Replace('\\', '/');

    private static FileVersion? Version(CommittedFile? file) => file is null ? null : FileVersion.Of(file.Bytes, file.Blob);

    /// <summary>
    /// (a) The plan of a checked-out base's delivery, path by path over the diff from <paramref name="current"/> to <paramref name="tip"/>.
    /// A path already at the tip is skipped. A path the person did not touch is written safely, an ignored copy that differs is
    /// backed up first. A path the person touched is written over only when they answered for exactly its bytes, or when it holds
    /// what the feature holds (the same change) or is the app's own file, each backed up first; otherwise it is asked about.
    /// </summary>
    public static Result<HandoffPlan, GitError> Plan(GitRepository checkout, GitRepository main, string current, string tip, AdvanceCheck check,
        SameFileHandoff? sameFile)
    {
        var plan = new HandoffPlan([], new(StringComparer.Ordinal), [], []);
        var root = checkout.WorkingDirectory!;
        // The folder a backup belongs in, named only for a linked worktree (the project's own folder follows the project).
        string? folder = main.WorkingDirectory is { } mainRoot && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mainRoot)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), GitNames.PathComparison) ? null : root;
        var comparer = StringComparer.FromComparison(GitNames.PathComparison);
        try
        {
            foreach (var path in check.Paths.Where(p => !check.AtTip.Contains(p)))
            {
                var tipRead = GitSameFile.Read(main, tip, path);
                var curRead = GitSameFile.Read(main, current, path);
                if (!tipRead.TryGetValue(out var tipFile) || !curRead.TryGetValue(out var curFile))
                    return tipRead.IsSuccess ? curRead.Error : tipRead.Error;
                var full = Path.Combine(root, path);
                var onDisk = File.Exists(full) ? File.ReadAllBytes(full) : null;
                var touched = check.Changes.Any(ch => ch.Paths.Contains(path, comparer));
                if (!touched && onDisk is not null && curFile is null && !check.Indexed.Contains(path))
                {
                    // Untracked and not listed by status. Ignored (as Git's own rules say, never guessed from status: a file inside a
                    // nested repository's folder is not listed either): it never counts as the person's change, but is never lost
                    // either, and its backup is offered with Restore. Anything else untracked is the person's change (review F-02).
                    var ignored = GitStatus.IsIgnored(checkout, path);
                    if (!ignored.TryGetValue(out var isIgnored))
                        return ignored.Error;
                    if (isIgnored)
                    {
                        if (tipFile is not null && BaseHandoff.SameText(onDisk, tipFile.Bytes) && GitCheckoutAdvance.IsLiteral(path))
                            plan.Apply.Add(path);
                        else if (sameFile?.Backup?.Invoke(path, folder, onDisk, BackupKind.Replaced) == true)
                            plan.Replace[path] = AtomicFile.Hash(onDisk);
                        else
                            plan.NotBackedUp.Add(path);
                        continue;
                    }
                    touched = true;
                }
                if (!touched)
                {
                    // Nothing of the person's here. A name a pathspec would read as a pattern is written literally (review F-01).
                    if (GitCheckoutAdvance.IsLiteral(path))
                        plan.Apply.Add(path);
                    else
                        plan.Replace[path] = onDisk is null ? Absent : AtomicFile.Hash(onDisk);
                    continue;
                }
                var mine = onDisk is null ? Absent : AtomicFile.Hash(onDisk);
                var answered = sameFile is not null && sameFile.Resolved.TryGetValue(path, out var sha) && sha == mine;
                var same = onDisk is null ? tipFile is null : tipFile is not null && BaseHandoff.SameText(onDisk, tipFile.Bytes);
                // Only the line endings differ from the person's own branch (a checkout made with core.autocrlf on, read with it off:
                // ci/M3-39 on Windows): not a change of theirs to ask about, but its bytes are still backed up before it is replaced.
                // A binary file has no line endings: a CR byte there is content, so it is still asked about.
                var lineEndingsOnly = onDisk is not null && curFile is not null && BaseHandoff.SameText(onDisk, curFile.Bytes)
                    && !GitSameFile.IsBinary(onDisk);
                if (!answered && !same && !lineEndingsOnly && !AppOwned(path))
                {
                    plan.Asked.Add(new SameFileEntry(path, onDisk is null ? null : FileVersion.Of(onDisk), Version(tipFile), Version(curFile))
                    {
                        Binary = GitSameFile.IsBinary(onDisk) || GitSameFile.IsBinary(tipFile?.Bytes),
                    });
                    continue;
                }
                // Answered versions were backed up when the answer was applied; the others are kept here, before anything is written.
                if (!answered && onDisk is not null && sameFile?.Backup?.Invoke(path, folder, onDisk, BackupKind.Replaced) != true)
                {
                    plan.NotBackedUp.Add(path);
                    continue;
                }
                var staged = Staged(checkout, path, curFile?.Blob, tipFile?.Blob, onDisk);
                if (!staged.TryGetValue(out var stagedBytes))
                    return staged.Error;
                if (stagedBytes is not null && sameFile?.Backup?.Invoke(path, folder, stagedBytes, BackupKind.Staged) != true)
                {
                    plan.NotBackedUp.Add(path);
                    continue;
                }
                plan.Replace[path] = mine;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new GitError(GitCodes.GitFailed, ex.Message);
        }
        return plan;
    }

    /// <summary>The person's staged version of <paramref name="path"/> when it is neither HEAD's, the tip's nor the working file: kept too.</summary>
    private static Result<byte[]?, GitError> Staged(GitRepository checkout, string path, string? head, string? tip, byte[]? onDisk)
    {
        var blob = GitCheckoutAdvance.IndexBlob(checkout, path);
        if (!blob.TryGetValue(out var id))
            return blob.Error;
        if (id is null || id == head || id == tip)
            return Result.Ok<byte[]?, GitError>(null);
        var bytes = GitCheckoutAdvance.IndexBytes(checkout, path);
        if (!bytes.TryGetValue(out var staged))
            return bytes.Error;
        return Result.Ok<byte[]?, GitError>(staged is not null && onDisk is not null && staged.AsSpan().SequenceEqual(onDisk) ? null : staged);
    }

    /// <summary>The first path in <paramref name="replace"/> whose working file no longer has the bytes the plan was made for; null when none.</summary>
    public static string? StillAnswered(string runIn, IReadOnlyDictionary<string, string> replace)
    {
        foreach (var (path, sha) in replace)
        {
            var full = Path.Combine(runIn, path);
            try
            {
                var now = File.Exists(full) ? AtomicFile.Hash(File.ReadAllBytes(full)) : Absent;
                if (now != sha)
                    return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return path;
            }
        }
        return null;
    }
}
