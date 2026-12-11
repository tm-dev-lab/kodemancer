using System.Diagnostics;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>Process identity for the run lock; faked in tests.</summary>
public interface IProcessProbe
{
    int CurrentPid { get; }

    /// <summary>Start time of a running process; null when it is not running or its start time cannot be read.</summary>
    DateTimeOffset? StartTimeOf(int pid);
}

/// <summary>The real probe. A process whose start time cannot be read is not one of ours, so its lock is stale.</summary>
public sealed class SystemProcessProbe : IProcessProbe
{
    public int CurrentPid => Environment.ProcessId;

    public DateTimeOffset? StartTimeOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited ? null : new DateTimeOffset(p.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// One delivery run per spec: <c>.kodemancer/state/&lt;spec&gt;.lock</c> holds the owner's PID and start time.
/// Acquire fails with <c>lock_held</c> while that process lives with the same start time; a lock whose PID is dead,
/// reused by another process (different start time) or unreadable for longer than a short grace is stale and taken over.
/// </summary>
public sealed class RunLock : IDisposable
{
    /// <summary>Start times read twice can differ by clock rounding; a reused PID starts later than this.</summary>
    private static readonly TimeSpan SameStart = TimeSpan.FromSeconds(1);

    /// <summary>A lock younger than this that does not parse yet is being written, not stale.</summary>
    private static readonly TimeSpan WriteGrace = TimeSpan.FromSeconds(5);

    /// <summary>A takeover takes milliseconds; a marker older than this was left by a crash.</summary>
    private static readonly TimeSpan MarkerTimeout = TimeSpan.FromSeconds(30);

    private readonly string _path;
    private readonly byte[] _content;
    private bool _released;

    private RunLock(string path, byte[] content, bool tookOver)
    {
        _path = path;
        _content = content;
        Takeover = tookOver ? new StaleRunTakeover(path) : null;
    }

    /// <summary>Set when this lock replaced one whose holder was dead (or its PID reused): proof for M2-03's stale <c>*.lock</c> clearing.</summary>
    public StaleRunTakeover? Takeover { get; }

    /// <summary>The nonce makes every lock's bytes unique, so "is it still the lock I judged" is a byte compare.</summary>
    private sealed record LockInfo(int Pid, DateTimeOffset StartedAt, string Nonce);

    public static Result<RunLock, DeliveryError> Acquire(string path, IProcessProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        // A lock without our real start time would look stale to every contender (two runs on one spec), so a
        // process that cannot read its own start time refuses to run rather than hold an unverifiable lock.
        if (probe.StartTimeOf(probe.CurrentPid) is not { } me)
        {
            return new DeliveryError(DeliveryCodes.LockUnverifiable, $"cannot read the start time of this process (PID {probe.CurrentPid}); the run lock could not be told apart from a stale one");
        }
        var content = JsonSerializer.SerializeToUtf8Bytes(new LockInfo(probe.CurrentPid, me, Guid.NewGuid().ToString("N")), DeliveryJson.Line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tookOver = false;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (TryCreate(path, content))
                {
                    return new RunLock(path, content, tookOver);
                }
                if (ReadOrNull(path) is not { } existing)
                {
                    continue; // Released or moved aside meanwhile.
                }
                if (Live(path, existing, probe) is { } pid)
                {
                    return new DeliveryError(DeliveryCodes.LockHeld, $"another delivery run (PID {pid}) holds this spec");
                }
                if (!RemoveStale(path, existing, content, out var removed))
                {
                    return new DeliveryError(DeliveryCodes.LockHeld, "another delivery run is taking over this spec");
                }
                tookOver |= removed;
            }
            return new DeliveryError(DeliveryCodes.LockHeld, "another delivery run took over this spec");
        }
        catch (Exception ex) when (SharedFile.IsContention(ex))
        {
            return new DeliveryError(DeliveryCodes.LockHeld, $"the run lock is in use by another process: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>
    /// Read-only: true unless the lock at <paramref name="path"/> is gone or provably stale (M2-12 asks this about other
    /// specs before the orphan sweep; it never takes them over). Anything it cannot read counts as live (fail closed).
    /// </summary>
    public static bool IsLive(string path, IProcessProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        try
        {
            return ReadOrNull(path) is { } existing && Live(path, existing, probe) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// M3-28: the process id the lock at <paramref name="path"/> names, or null when it is gone, being written or cannot be
    /// read. Says nothing about whether that process is alive (<see cref="IsLive"/> does): the app uses it to tell a run it
    /// hosts from one another process holds (the command line).
    /// </summary>
    public static int? HolderPid(string path)
    {
        try
        {
            return ReadOrNull(path) is { } existing && Holder(existing) is { } info ? info.Pid : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>M2-29: the project lock taken with this spec lock; released with it.</summary>
    internal RunLock? Companion { get; set; }

    /// <summary>Removes the lock, then its <see cref="Companion"/> (reverse order of taking), if still ours. Idempotent.</summary>
    public void Dispose()
    {
        if (_released)
        {
            return;
        }
        _released = true;
        try
        {
            if (ReadOrNull(_path) is { } now && now.AsSpan().SequenceEqual(_content))
            {
                File.Delete(_path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"run lock not released: {_path}: {ex.Message}");
        }
        finally
        {
            Companion?.Dispose(); // taken first, released last
        }
    }

    /// <summary>Holder PID when the lock belongs to a live process; an unreadable lock counts as live while young (being written).</summary>
    private static int? Live(string path, byte[] existing, IProcessProbe probe)
    {
        if (Holder(existing) is not { } holder)
        {
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < WriteGrace ? 0 : null;
        }
        return probe.StartTimeOf(holder.Pid) is { } started && (started - holder.StartedAt).Duration() <= SameStart
            ? holder.Pid
            : null;
    }

    /// <summary>
    /// <see cref="FileMode.CreateNew"/> is atomic on Windows and Unix: exactly one creator wins. A name that just
    /// vanished, or (Windows) is still pending delete, is retried briefly; contention left after that propagates.
    /// </summary>
    private static bool TryCreate(string path, byte[] content)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete);
                fs.Write(content);
                fs.Flush(flushToDisk: true);
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                return false;
            }
            catch (Exception ex) when (i < 5 && (ex is IOException || SharedFile.IsContention(ex)))
            {
                Thread.Sleep(10 * (i + 1));
            }
        }
    }

    /// <summary>Reads while a writer may still hold the file (Windows sharing) or a contender may move it.</summary>
    private static byte[]? ReadOrNull(string path)
    {
        try
        {
            using var fs = SharedFile.OpenRead(path);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            return ms.ToArray();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && !File.Exists(path))
        {
            return null; // Pending delete (another handle still open): already gone for our purposes.
        }
    }

    /// <summary>
    /// Stale takeover. Only the holder of the <c>.takeover</c> marker (taken with CreateNew, so one contender wins)
    /// removes the stale lock, and only if its bytes are still the ones judged stale: a moved-aside or re-read-then-
    /// delete scheme without the marker let a slow contender remove a fresh lock (two winners in the race test).
    /// A marker left by a crash is abandoned after <see cref="MarkerTimeout"/>. False when another contender holds it.
    /// </summary>
    private static bool RemoveStale(string path, byte[] judged, byte[] content, out bool removed)
    {
        removed = false;
        var marker = path + ".takeover";
        if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) > MarkerTimeout)
        {
            File.Delete(marker);
        }
        if (!TryCreate(marker, content))
        {
            return false;
        }
        try
        {
            if (ReadOrNull(path) is { } now && now.AsSpan().SequenceEqual(judged))
            {
                File.Delete(path);
                removed = true;
            }
            return true;
        }
        finally
        {
            File.Delete(marker);
        }
    }

    private static LockInfo? Holder(byte[] json)
    {
        try
        {
            return JsonSerializer.Deserialize<LockInfo>(json, DeliveryJson.Line);
        }
        catch (JsonException)
        {
            return null; // Empty or cut lock: a crash while creating it, or a write in progress.
        }
    }
}

/// <summary>
/// Proof that a run lock was taken over from a dead process (M2-03): only <see cref="RunLock"/> mints it, so Git
/// <c>*.lock</c> files left by that process may be cleared in app-owned git dirs of <see cref="SpecId"/>.
/// </summary>
public sealed class StaleRunTakeover
{
    internal StaleRunTakeover(string lockPath)
    {
        LockPath = Path.GetFullPath(lockPath);
        SpecId = Path.GetFileNameWithoutExtension(LockPath);
    }

    public string LockPath { get; }

    /// <summary>The spec whose run lock was taken over (<c>&lt;spec&gt;.lock</c>).</summary>
    public string SpecId { get; }
}
