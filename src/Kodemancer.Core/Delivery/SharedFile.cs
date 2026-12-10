namespace Kodemancer.Core.Delivery;

/// <summary>
/// File sharing rules for delivery files, which a concurrent <c>status</c>, a scanner or the indexer may open at any
/// time. Our readers share Read, Write and Delete, so they never block an append, and they are short-lived.
/// On Windows any open handle, even one sharing Delete, blocks a replace (<c>File.Move</c> over the target fails with
/// access denied; verified in Windows CI). Two mechanisms: within this process, our reads and our replaces of a path
/// take the same per-path lock (<see cref="Guard"/>), so our own loads never starve a save, nor a replace in flight fail
/// a load (DLV-006). Across processes the bounded retry remains: contention is retried with jittered exponential backoff
/// for a few seconds, then reported as <c>file_busy</c> with the target unchanged, so the caller can retry. The lock is
/// never held while sleeping: only the outermost <see cref="Retry{T}(string?, Func{T})"/> of a path sleeps, between
/// attempts and outside the lock; contention inside an attempt (a nested read) propagates to it as an exception.
/// </summary>
internal static class SharedFile
{
    /// <summary>Total retry budget: a loaded CI runner or another process's reads may hold the file for a while.</summary>
    internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(3);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Locks =
        new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>The in-process lock of a path, shared by our reads and replaces of it (reentrant: a save compares under it).</summary>
    public static object Guard(string path) => Locks.GetOrAdd(Path.GetFullPath(path), _ => new object());

    /// <summary>Opens for reading without excluding writers or appenders (a replace on Windows still waits for it to close).</summary>
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>All bytes of a file opened with <see cref="OpenRead"/>, contention retried (<see cref="Retry{T}(string?, Func{T})"/>).</summary>
    public static byte[] ReadAllBytes(string path) => Retry(path, () => ReadOnce(path));

    /// <summary>One attempt at <see cref="ReadAllBytes"/>: contention throws, for the caller's own retry to handle.</summary>
    public static byte[] ReadOnce(string path)
    {
        using var fs = OpenRead(path);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Contention, not an I/O failure. Windows: a sharing or lock violation (another handle holds the file, HRESULT
    /// code 32/33), or access denied on a file whose delete is still pending while a reader has it open. Unix: .NET
    /// emulates FileShare.None with an advisory lock and reports a conflict as EWOULDBLOCK (HResult = errno: 11 on
    /// Linux, 35 on macOS); there an access-denied stays a real permission error.
    /// </summary>
    public static bool IsContention(Exception ex) => OperatingSystem.IsWindows()
        ? ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33)
        : ex is IOException && ex.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);

    /// <summary>Runs <paramref name="action"/>, retrying contention with jittered backoff within <see cref="Budget"/>; the last failure propagates.</summary>
    public static T Retry<T>(Func<T> action) => Retry(null, action);

    /// <summary>
    /// As <see cref="Retry{T}(Func{T})"/>, each attempt under the <see cref="Guard"/> of <paramref name="path"/> when
    /// given. The lock is released while sleeping, so the other side (and other processes) get their turn. Called while
    /// this thread already holds the guard (a nested attempt), it runs once without retrying: sleeping there would hold
    /// the lock, so contention propagates to the outermost retry, which releases the lock, sleeps and retries.
    /// </summary>
    public static T Retry<T>(string? path, Func<T> action)
    {
        var guard = path is null ? null : Guard(path);
        if (guard is not null && Monitor.IsEntered(guard))
        {
            return action();
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var delay = 5;
        while (true)
        {
            try
            {
                if (guard is null)
                {
                    return action();
                }
                lock (guard)
                {
                    return action();
                }
            }
            catch (Exception ex) when (clock.Elapsed < Budget && IsContention(ex))
            {
                Sleep(guard, delay / 2 + Random.Shared.Next(delay)); // Jitter avoids lock-step with another retrier.
                delay = Math.Min(delay * 2, 200);
            }
        }
    }

    /// <summary>Test seam: retry sleeps taken, and those taken while holding a path's guard (must stay 0).</summary>
    internal static int Sleeps, SleepsUnderGuard;

    private static void Sleep(object? guard, int milliseconds)
    {
        Interlocked.Increment(ref Sleeps);
        if (guard is not null && Monitor.IsEntered(guard))
        {
            Interlocked.Increment(ref SleepsUnderGuard);
        }
        Thread.Sleep(milliseconds);
    }

    /// <summary>
    /// The coded error for a failed file operation: <c>file_busy</c> for contention left after the retries, else
    /// <c>io_error</c>. Known limit: on Windows every access-denied counts as contention (a pending delete reports it
    /// too), so a real permission error such as a read-only target is also retried and reported as <c>file_busy</c>.
    /// </summary>
    public static DeliveryError ErrorOf(Exception ex) =>
        new(IsContention(ex) ? DeliveryCodes.FileBusy : DeliveryCodes.IoError, ex.Message);
}
