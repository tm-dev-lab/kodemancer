using System.Security.Cryptography;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>A file read: its bytes and SHA-256, or <see cref="Exists"/> false when there is no file.</summary>
public sealed record FileSnapshot(bool Exists, byte[] Bytes, string? Hash)
{
    public static readonly FileSnapshot Missing = new(false, [], null);
}

/// <summary>
/// Atomic, compare-before-write file access for delivery files (DLV-005/006). A write names the hash it expects the
/// file to have now (null: the file must not exist); if the file changed underneath, nothing is written and the
/// result is <c>external_edit</c>. The content is written to a temp file in the same folder and moved over the target.
/// Sharing (see <see cref="SharedFile"/>): on Windows any open handle, ours included, blocks the replace; it is
/// done under the in-process lock our reads take, retried for a few seconds against other processes, and then is
/// <c>file_busy</c>, never a half-written file.
/// </summary>
public static class AtomicFile
{
    /// <summary>Lower-case hex SHA-256 of the bytes; also the approval hash of a task file.</summary>
    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static Result<FileSnapshot, DeliveryError> Read(string path)
    {
        try
        {
            return Snapshot(path, SharedFile.ReadAllBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SharedFile.ErrorOf(ex);
        }
    }

    /// <summary>The file read with <paramref name="read"/>; I/O failures other than a missing file throw.</summary>
    private static FileSnapshot Snapshot(string path, Func<string, byte[]> read)
    {
        if (!File.Exists(path))
        {
            return FileSnapshot.Missing;
        }
        try
        {
            var bytes = read(path);
            return new FileSnapshot(true, bytes, Hash(bytes));
        }
        catch (FileNotFoundException)
        {
            return FileSnapshot.Missing; // Removed between the check and the open.
        }
    }

    /// <summary>Writes <paramref name="bytes"/> if the file still has <paramref name="expectedHash"/>; returns the new hash.</summary>
    public static Result<string, DeliveryError> Write(string path, ReadOnlySpan<byte> bytes, string? expectedHash)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(dir);
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            // On Windows any open handle blocks the replace, even one sharing Delete. Our own reads of this path take
            // the same in-process lock, so they cannot hold it during the move; other processes' handles are retried
            // (bounded, jittered) and then reported as file_busy with the target unchanged. The compare runs right
            // before every move attempt, under the lock: whoever held the file meanwhile may have changed it (DLV-005).
            // It is the only compare, so every read-side contention of a save meets it: the read is a single attempt
            // whose contention throws to this Retry, which releases the lock to sleep. A changed file is reported
            // after the temp file was written; the temp file is then removed.
            var refused = SharedFile.Retry(path, () =>
            {
                if (Changed(path, Snapshot(path, SharedFile.ReadOnce), expectedHash) is { } error)
                {
                    return error;
                }
                File.Move(temp, path, overwrite: true);
                return null;
            });
            if (refused is not null)
            {
                TryDelete(temp);
                return refused;
            }
            return Hash(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return SharedFile.ErrorOf(ex);
        }
    }

    /// <summary>Null when the file <paramref name="now"/> still has <paramref name="expectedHash"/>; else <c>external_edit</c>.</summary>
    private static DeliveryError? Changed(string path, FileSnapshot now, string? expectedHash)
    {
        if (string.Equals(now.Hash, expectedHash, StringComparison.Ordinal))
        {
            return null;
        }
        var what = now.Exists ? "changed since it was read" : "was removed since it was read";
        return new DeliveryError(DeliveryCodes.ExternalEdit, $"{Path.GetFileName(path)} {(expectedHash is null ? "already exists" : what)}; not overwritten (DLV-005)");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"temp file not removed: {path}: {ex.Message}");
        }
    }
}
