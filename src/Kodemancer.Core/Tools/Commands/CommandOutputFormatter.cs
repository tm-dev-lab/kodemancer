using System.Globalization;
using System.Text;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// Model-facing text of a command result. The <c>exit: </c> prefix is a parsed marker (rulebook
/// chapter 02 open question 6), kept language-independent.
/// </summary>
public static class CommandOutputFormatter
{
    /// <summary>LTP-061: the combined result is reduced to 16 KiB head + 48 KiB tail.</summary>
    public const int CombinedHeadBytes = 16 * 1024;

    public const int CombinedTailBytes = 48 * 1024;

    /// <summary>LTP-059: on timeout only the last 12 KiB is kept, from a line boundary.</summary>
    public const int TimeoutTailBytes = 12 * 1024;

    public const string TimeoutGuidance =
        "the command did not finish within the limit; do not repeat the same command. If it is a server/watcher, do not run it in the foreground";

    public static string Format(CommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var body = Body(result);
        var sb = new StringBuilder();
        sb.Append("exit: ").Append(Header(result)).Append('\n');
        if (result.Termination == CommandTermination.TimedOut)
        {
            // LTP-059: partial output, tail only, then the fixed guidance.
            var tail = TailFromLine(body, TimeoutTailBytes);
            sb.Append(tail);
            if (tail.Length > 0 && !tail.EndsWith('\n'))
            {
                sb.Append('\n');
            }
            sb.Append(TimeoutGuidance);
            if (result.StdoutBytes + result.StderrBytes == 0 && body.Length == 0)
            {
                // Decision Log Q2: silence until the limit may be a hidden elevation prompt.
                sb.Append('\n').Append(ElevationGuidance.SilentTimeoutHint);
            }
            return sb.ToString();
        }
        sb.Append(KeepHeadTail(body, CombinedHeadBytes, CombinedTailBytes));
        var notes = new List<string>();
        var seconds = result.Duration.TotalSeconds;
        if (result.Termination != CommandTermination.Cancelled && result.Timeout > TimeSpan.Zero && result.Duration > result.Timeout / 2)
        {
            // LTP-060
            notes.Add(Invariant($"[ran for {(int)seconds} s, near the limit of {(int)result.Timeout.TotalSeconds} s; avoid repeating it without need]"));
        }
        if (LimitNote(result) is { } limit)
        {
            notes.Add(limit);
        }
        if (result.Termination == CommandTermination.Cancelled)
        {
            notes.Add("[the command was stopped before it finished]");
        }
        foreach (var n in notes)
        {
            if (sb.Length > 0 && sb[^1] != '\n')
            {
                sb.Append('\n');
            }
            sb.Append(n);
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>LTP-064: names the limit and its value, what to change, and not to repeat.</summary>
    public static string? LimitNote(CommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Termination switch
        {
            CommandTermination.ProcessLimit => Invariant(
                $"[the command hit the process limit ({result.Limits.MaxProcesses} processes): use fewer parallel workers or fix the runaway recursion that spawns processes; do not repeat the same command]"),
            CommandTermination.MemoryLimit => Invariant(
                $"[the command hit the memory limit ({result.Limits.MemoryMiB} MiB): use fewer workers or smaller data, or fix the leak or recursion; do not repeat the same command]"),
            _ => null,
        };
    }

    /// <summary>LTP-061 result shape: stdout, then <c>\nstderr:\n</c> and stderr when it is not empty.</summary>
    public static string Body(CommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Stderr.Length == 0 ? result.Stdout : result.Stdout + "\nstderr:\n" + result.Stderr;
    }

    /// <summary>Keeps the first <paramref name="headBytes"/> and last <paramref name="tailBytes"/> bytes with a marker, on UTF-8 boundaries.</summary>
    public static string KeepHeadTail(string text, int headBytes, int tailBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= headBytes + tailBytes)
        {
            return text;
        }
        var headEnd = OutputCap.BackToBoundary(bytes, headBytes);
        var tailStart = ForwardToBoundary(bytes, bytes.Length - tailBytes);
        return Encoding.UTF8.GetString(bytes, 0, headEnd)
            + HeadTailBuffer.OmittedLine(tailStart - headEnd)
            + Encoding.UTF8.GetString(bytes, tailStart, bytes.Length - tailStart);
    }

    /// <summary>LTP-059: the last <paramref name="tailBytes"/> bytes, starting at a line boundary, after a marker.</summary>
    public static string TailFromLine(string text, int tailBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= tailBytes)
        {
            return text;
        }
        var start = bytes.Length - tailBytes;
        var newline = Array.IndexOf(bytes, (byte)'\n', start);
        start = newline >= 0 && newline + 1 < bytes.Length ? newline + 1 : ForwardToBoundary(bytes, start);
        return HeadTailBuffer.OmittedLine(start).TrimStart('\n') + Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    private static string Header(CommandResult r) => r.Termination switch
    {
        CommandTermination.TimedOut => Invariant($"timeout ({(int)r.Timeout.TotalSeconds} s)"),
        CommandTermination.Cancelled => "cancelled",
        CommandTermination.ProcessLimit when r.LimitEvidence == LimitEvidence.JobNotification => "killed (process limit)",
        CommandTermination.MemoryLimit when r.LimitEvidence == LimitEvidence.JobNotification => "killed (memory limit)",
        _ => r.ExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "unknown",
    };

    private static int ForwardToBoundary(byte[] bytes, int index)
    {
        var i = Math.Clamp(index, 0, bytes.Length);
        while (i < bytes.Length && (bytes[i] & 0xC0) == 0x80)
        {
            i++;
        }
        return i;
    }

    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
