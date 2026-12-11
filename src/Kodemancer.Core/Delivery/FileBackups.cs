using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>Whose version of a file a backup holds (M3-39).</summary>
public enum BackupKind
{
    /// <summary>The person's version (their working file, or their commit on their branch).</summary>
    Yours,

    /// <summary>The AI's version (the feature's).</summary>
    Ai,

    /// <summary>The version "Join both" wrote (kept so a rerun never pays for the same join twice).</summary>
    Joined,

    /// <summary>What a Restore replaced in the working folder.</summary>
    BeforeRestore,

    /// <summary>An ignored or app-owned file the delivery replaced without asking (ignored files never count as the person's change).</summary>
    Replaced,

    /// <summary>The person's staged version of a file the delivery replaced (their index held another version than their working file).</summary>
    Staged,
}

/// <summary>
/// One backup: the exact bytes of <see cref="Path"/> (repository-relative, <c>/</c>-separated) as they were, stored under
/// <see cref="Sha256"/>. <see cref="Shown"/>: the app offers Restore for it (the version not kept); <see cref="Question"/> is the
/// same-file question it was made for.
/// </summary>
public sealed record FileBackup(string Id, string Path, BackupKind Kind, string Sha256, long Size, DateTimeOffset At, string Question, bool Shown)
{
    /// <summary>When Restore last put these bytes back in the working folder; null when never.</summary>
    public DateTimeOffset? RestoredAt { get; init; }

    /// <summary>
    /// The working folder the bytes belong in (where the person's branch was checked out: the main checkout or a linked worktree);
    /// Restore writes there and nowhere else. Null: the project's own folder.
    /// </summary>
    public string? Folder { get; init; }
}

/// <summary>The manifest of a feature's backups (<c>.kodemancer/state/&lt;spec&gt;.backups/manifest.json</c>).</summary>
public sealed record BackupManifest(IReadOnlyList<FileBackup> Backups);

/// <summary>Stable codes of the backups.</summary>
public static class BackupCodes
{
    /// <summary>The backup could not be written or read back identical: nothing was changed.</summary>
    public const string NotSaved = "backup_not_saved";

    public const string NotFound = "backup_not_found";

    /// <summary>The stored bytes no longer hash to their name (damaged on disk): nothing is restored.</summary>
    public const string Damaged = "backup_damaged";

    /// <summary>The path a backup names is not a plain path inside the project folder.</summary>
    public const string UnsafePath = "backup_unsafe_path";

    /// <summary>The working file changed while it was being restored: nothing was written (compare-before-write).</summary>
    public const string Changed = "backup_restore_changed";
}

/// <summary>
/// M3-39: "nothing is lost". The versions of a file a same-file answer does not keep, and whatever the app removes from the
/// working folder, are copied here first, verified (read back, hashed) before the change, and kept in the app's state for the
/// project (<c>.kodemancer/state/</c>, never tracked by Git, never inside the repository's tracked files and never a Git object a
/// garbage collection could prune). Content-addressed: the bytes live under their SHA-256, so the same version is stored once,
/// a crash mid-write leaves no half file under a real name, and Restore can check it puts the exact bytes back. The manifest
/// lives beside them, outside the feature's state file, so a state rebuilt from Git keeps every backup. Results, never exceptions.
/// </summary>
public sealed class FileBackups(DeliveryPaths paths, string specId)
{
    private const string ManifestName = "manifest.json";

    public string Folder { get; } = System.IO.Path.Combine(paths.StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".backups");

    private string ManifestFile => System.IO.Path.Combine(Folder, ManifestName);

    private string Content(string sha) => System.IO.Path.Combine(Folder, sha + ".bin");

    /// <summary>Every backup recorded, oldest first; none when the folder does not exist yet.</summary>
    public Result<IReadOnlyList<FileBackup>, DeliveryError> List()
    {
        var read = AtomicFile.Read(ManifestFile);
        if (!read.TryGetValue(out var snap))
            return read.Error;
        if (!snap.Exists)
            return Result.Ok<IReadOnlyList<FileBackup>, DeliveryError>([]);
        var parsed = DeliveryJson.Deserialize<BackupManifest>(snap.Bytes);
        return parsed.TryGetValue(out var manifest) ? Result.Ok<IReadOnlyList<FileBackup>, DeliveryError>(manifest.Backups) : parsed.Error;
    }

    /// <summary>
    /// Saves <paramref name="bytes"/> as <paramref name="kind"/> of <paramref name="path"/> for <paramref name="question"/>, reads the
    /// stored copy back and checks its hash, then records it (once per question, path and kind: a rerun finds it). Saved again with
    /// another <paramref name="shown"/> (an answer changed after a question was asked again), the entry follows the latest answer.
    /// </summary>
    public Result<FileBackup, DeliveryError> Save(string path, BackupKind kind, byte[] bytes, string question, bool shown, DateTimeOffset now,
        string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (!IsPlainPath(path))
            return new DeliveryError(BackupCodes.UnsafePath, $"'{path}' is not a plain path inside the project");
        var sha = AtomicFile.Hash(bytes);
        var stored = Store(sha, bytes);
        if (stored is not null)
            return stored;
        var listed = ManifestSnapshot();
        if (!listed.TryGetValue(out var current))
            return listed.Error;
        if (current.Backups.FirstOrDefault(b => b.Question == question && b.Path == path && b.Kind == kind && b.Sha256 == sha) is { } known)
        {
            if (known.Shown == shown && known.Folder == folder)
                return known;
            // Review F-03: Restore offers the version the latest answer did not keep, never the one it kept.
            var updated = known with { Shown = shown, Folder = folder };
            var rewritten = AtomicFile.Write(ManifestFile, DeliveryJson.Serialize(new BackupManifest([.. current.Backups.Select(b => b.Id == known.Id ? updated : b)])),
                current.Hash);
            return rewritten.IsSuccess ? updated : new DeliveryError(BackupCodes.NotSaved, $"the backup list could not be saved: {rewritten.Error.Detail}");
        }
        var entry = new FileBackup($"{question}-{current.Backups.Count + 1}", path, kind, sha, bytes.LongLength, now, question, shown) { Folder = folder };
        var written = AtomicFile.Write(ManifestFile, DeliveryJson.Serialize(new BackupManifest([.. current.Backups, entry])), current.Hash);
        return written.IsSuccess ? entry : new DeliveryError(BackupCodes.NotSaved, $"the backup list could not be saved: {written.Error.Detail}");
    }

    /// <summary>
    /// The question a backup made by a delivery with no same-file answer belongs to (an ignored file or a staged copy replaced
    /// without asking): one per feature tip, so the delivered page can offer Restore for what that delivery replaced.
    /// </summary>
    public static string DeliveryKey(string? tip) => "delivery-" + (tip is { Length: >= 16 } t ? t[..16] : tip ?? "unknown");

    /// <summary>True when the bytes named <paramref name="sha"/> are stored and still hash to it.</summary>
    public bool Holds(string sha) => Read(sha).IsSuccess;

    /// <summary>The stored bytes named <paramref name="sha"/>, checked against their name.</summary>
    public Result<byte[], DeliveryError> Read(string sha)
    {
        if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigitLower))
            return new DeliveryError(BackupCodes.NotFound, "not a backup name");
        var read = AtomicFile.Read(Content(sha));
        if (!read.TryGetValue(out var snap))
            return read.Error;
        if (!snap.Exists)
            return new DeliveryError(BackupCodes.NotFound, $"backup {sha[..8]} is not stored");
        return snap.Hash == sha ? snap.Bytes : new DeliveryError(BackupCodes.Damaged, $"backup {sha[..8]} no longer reads back as stored");
    }

    /// <summary>
    /// Restore: puts the exact bytes of backup <paramref name="id"/> back at its path in the folder it came from (<see cref="FileBackup.Folder"/>,
    /// else <paramref name="root"/>), and nowhere else (no commit, no branch, no index). What the file holds now is backed up first (verified), unless it already
    /// is those bytes; the write is compare-before-write, so a file changed meanwhile is never overwritten. Idempotent.
    /// </summary>
    public Result<FileBackup, DeliveryError> Restore(string root, string id, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var listed = List();
        if (!listed.TryGetValue(out var all))
            return listed.Error;
        if (all.FirstOrDefault(b => b.Id == id) is not { } backup)
            return new DeliveryError(BackupCodes.NotFound, $"no backup '{id}'");
        var bytes = Read(backup.Sha256);
        if (!bytes.TryGetValue(out var content))
            return bytes.Error;
        var folder = backup.Folder ?? root;
        if (!Directory.Exists(folder))
            return new DeliveryError(BackupCodes.NotFound, $"the folder {folder} the backup belongs in is no longer there; nothing was written");
        if (Target(folder, backup.Path) is not { } target)
            return new DeliveryError(BackupCodes.UnsafePath, $"'{backup.Path}' is not a plain path inside the project");
        var found = AtomicFile.Read(target);
        if (!found.TryGetValue(out var present))
            return found.Error;
        if (present.Exists && present.Hash != backup.Sha256)
        {
            var aside = Save(backup.Path, BackupKind.BeforeRestore, present.Bytes, backup.Question, shown: false, now, backup.Folder);
            if (!aside.IsSuccess)
                return aside.Error;
        }
        if (!present.Exists || present.Hash != backup.Sha256)
        {
            var written = AtomicFile.Write(target, content, present.Exists ? present.Hash : null);
            if (!written.IsSuccess)
                return written.Error.Code == DeliveryCodes.ExternalEdit
                    ? new DeliveryError(BackupCodes.Changed, $"{backup.Path} changed while it was being restored; nothing was written")
                    : written.Error;
        }
        return Mark(backup.Id, now);
    }

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="root"/>, or null when it would leave it.</summary>
    public static string? Target(string root, string relative)
    {
        if (!IsPlainPath(relative))
            return null;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
        var rootFull = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar;
        return full.StartsWith(rootFull, Git.GitNames.PathComparison) ? full : null;
    }

    /// <summary>A repository-relative path: <c>/</c>-separated, no empty, <c>.</c> or <c>..</c> part, never inside <c>.git</c>.</summary>
    public static bool IsPlainPath(string path) =>
        !string.IsNullOrEmpty(path) && path[0] != '/' && !path.Contains('\\', StringComparison.Ordinal) && !path.Contains(':', StringComparison.Ordinal)
        && path.Split('/').All(p => p is not ("" or "." or "..") && !p.Equals(".git", StringComparison.OrdinalIgnoreCase));

    private Result<FileBackup, DeliveryError> Mark(string id, DateTimeOffset now)
    {
        var listed = ManifestSnapshot();
        if (!listed.TryGetValue(out var current))
            return listed.Error;
        var marked = current.Backups.Select(b => b.Id == id ? b with { RestoredAt = now } : b).ToList();
        var written = AtomicFile.Write(ManifestFile, DeliveryJson.Serialize(new BackupManifest(marked)), current.Hash);
        return written.IsSuccess ? marked.First(b => b.Id == id) : written.Error;
    }

    private sealed record Snapshot(IReadOnlyList<FileBackup> Backups, string? Hash);

    private Result<Snapshot, DeliveryError> ManifestSnapshot()
    {
        var read = AtomicFile.Read(ManifestFile);
        if (!read.TryGetValue(out var snap))
            return read.Error;
        if (!snap.Exists)
            return new Snapshot([], null);
        var parsed = DeliveryJson.Deserialize<BackupManifest>(snap.Bytes);
        // A damaged list is never replaced: its backups would be lost from Restore. The bytes stay on disk either way.
        return parsed.TryGetValue(out var manifest) ? new Snapshot(manifest.Backups, snap.Hash)
            : new DeliveryError(BackupCodes.NotSaved, "the backup list cannot be read: " + parsed.Error.Detail);
    }

    /// <summary>Writes the content file once (atomic, under its hash) and reads it back: null when stored and verified.</summary>
    private DeliveryError? Store(string sha, byte[] bytes)
    {
        var file = Content(sha);
        if (!Read(sha).IsSuccess)
        {
            var existing = AtomicFile.Read(file);
            var written = AtomicFile.Write(file, bytes, existing.TryGetValue(out var e) && e.Exists ? e.Hash : null);
            if (!written.IsSuccess)
                return new DeliveryError(BackupCodes.NotSaved, $"the backup could not be written: {written.Error.Detail}");
        }
        return Read(sha).IsSuccess ? null : new DeliveryError(BackupCodes.NotSaved, "the backup did not read back as written");
    }
}
