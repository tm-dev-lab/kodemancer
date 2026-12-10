namespace Kodemancer.Core.Delivery;

/// <summary>
/// File sharing rules for delivery files, which a concurrent <c>status</c>, a scanner or the indexer may open at any
/// time. Our readers share Read, Write and Delete, so they never block an append, and they are short-lived.
/// On Windows any open handle, even one sharing Delete, blocks a replace (<c>File.Move</c> over the target fails with
/// access denied; verified in Windows CI). The mechanism is therefore the bounded retry: writers retry contention long
/// enough to outlast one of our reads, then report <c>file_busy</c> with the target unchanged, so the caller can retry.
/// </summary>
internal static class SharedFile
{
    /// <summary>Sleeps of 10, 20, ... 90 ms: about 0.45 s in all, hundreds of times one read of a state file.</summary>
    private const int Attempts = 10;

    /// <summary>Opens for reading without excluding writers or appenders (a replace on Windows still waits for it to close).</summary>
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>All bytes of a file opened with <see cref="OpenRead"/>.</summary>
    public static byte[] ReadAllBytes(string path) => Retry(() =>
    {
        using var fs = OpenRead(path);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    });

    /// <summary>
    /// Contention, not an I/O failure. Windows: a sharing or lock violation (another handle holds the file, HRESULT
    /// code 32/33), or access denied on a file whose delete is still pending while a reader has it open. Unix: .NET
    /// emulates FileShare.None with an advisory lock and reports a conflict as EWOULDBLOCK (HResult = errno: 11 on
    /// Linux, 35 on macOS); there an access-denied stays a real permission error.
    /// </summary>
    public static bool IsContention(Exception ex) => OperatingSystem.IsWindows()
        ? ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33)
        : ex is IOException && ex.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);

    /// <summary>Runs <paramref name="action"/>, retrying contention with a short backoff (about 0.45 s of sleeps in all); the last failure propagates.</summary>
    public static T Retry<T>(Func<T> action)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (i < Attempts && IsContention(ex))
            {
                Thread.Sleep(10 * i);
            }
        }
    }

    /// <summary>
    /// The coded error for a failed file operation: <c>file_busy</c> for contention left after the retries, else
    /// <c>io_error</c>. Known limit: on Windows every access-denied counts as contention (a pending delete reports it
    /// too), so a real permission error such as a read-only target is also retried and reported as <c>file_busy</c>.
    /// </summary>
    public static DeliveryError ErrorOf(Exception ex) =>
        new(IsContention(ex) ? DeliveryCodes.FileBusy : DeliveryCodes.IoError, ex.Message);
}
