using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-064 text heuristic for a non-zero exit that a limit may have caused, used when no Job
/// Object notification says so (the POSIX runner, or a limit the OS enforced elsewhere).
/// Process-creation refusal is checked before out-of-memory: a fork bomb can also end in OOM.
/// </summary>
public static partial class LimitMarkers
{
    private static readonly string[] ProcessMarkers =
    [
        "can't fork", "cannot fork", "fork failed", "fork: retry", "resource temporarily unavailable",
        "unable to create new native thread", "unable to create native thread", "failed to spawn thread",
    ];

    // LTP-064 Windows note adds .NET OutOfMemoryException and Win32 ERROR_NOT_ENOUGH_QUOTA (1816) / ERROR_NOT_ENOUGH_MEMORY (8).
    private static readonly string[] MemoryMarkers =
    [
        "out of memory", "cannot allocate memory", "memoryerror", "std::bad_alloc", "memory allocation of",
        "outofmemoryexception", "not enough quota is available", "not enough memory resources are available",
        "error_not_enough_quota", "error_not_enough_memory",
    ];

    /// <summary>The limit the output points to, or null. Only meaningful for a non-zero, non-timeout exit.</summary>
    public static CommandTermination? Classify(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (ProcessMarkers.Any(m => output.Contains(m, StringComparison.OrdinalIgnoreCase)) || EagainNearSpawn().IsMatch(output))
        {
            return CommandTermination.ProcessLimit;
        }
        if (MemoryMarkers.Any(m => output.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            return CommandTermination.MemoryLimit;
        }
        return null;
    }

    /// <summary><c>EAGAIN</c> on the same line as a fork/spawn/thread/process word.</summary>
    [GeneratedRegex(@"(?im)^.*(\beagain\b.*\b(fork|spawn|thread|process)|\b(fork|spawn|thread|process).*\beagain\b).*$")]
    private static partial Regex EagainNearSpawn();
}
