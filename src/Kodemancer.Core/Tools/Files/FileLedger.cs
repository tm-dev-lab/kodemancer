using System.Security.Cryptography;

namespace Kodemancer.Core.Tools.Files;

/// <summary>What a file looked like when the session last read or wrote it (LTP-045).</summary>
public sealed record FileStamp(long LastWriteTicks, long Size, string Sha256);

/// <summary>
/// Per-session record of files read or written, for read-before-overwrite and staleness checks
/// (LTP-045). The SHA-256 catches edits that keep mtime and size.
/// </summary>
public sealed class FileLedger
{
    public const string UnreadMessage =
        "the file exists and was not read in this session; read it first or use apply_patch";

    public const string StaleMessage = "the file changed since it was read; re-read it";

    private readonly Dictionary<string, FileStamp> _stamps = new(PathSandbox.PathComparer);
    private readonly Lock _lock = new();

    public FileStamp Record(string realPath)
    {
        var stamp = Compute(realPath);
        lock (_lock)
        {
            _stamps[realPath] = stamp;
        }
        return stamp;
    }

    public FileStamp? Get(string realPath)
    {
        lock (_lock)
        {
            return _stamps.GetValueOrDefault(realPath);
        }
    }

    /// <summary>
    /// Null when the change may proceed; otherwise the refusal. New files always pass.
    /// <paramref name="requireRead"/> is true for write_file and false for patch tools, which read the file themselves.
    /// </summary>
    public string? CheckBeforeChange(string realPath, bool requireRead)
    {
        if (!File.Exists(realPath))
        {
            return null;
        }
        var known = Get(realPath);
        if (known is null)
        {
            return requireRead ? UnreadMessage : null;
        }
        return known == Compute(realPath) ? null : StaleMessage;
    }

    public static FileStamp Compute(string realPath)
    {
        var info = new FileInfo(realPath);
        using var stream = TextFile.OpenRead(realPath);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        return new FileStamp(info.LastWriteTimeUtc.Ticks, info.Length, hash);
    }
}
