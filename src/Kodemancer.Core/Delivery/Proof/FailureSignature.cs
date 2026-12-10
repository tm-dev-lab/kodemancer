using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Delivery.Proof;

/// <summary>
/// DLV-034: a proof failure reduced to what must match for "the same failure": exit code, timed-out flag, the index of the
/// failed entry and the normalized last output lines. Only the app's captured output feeds it, never executor prose.
/// Compare with <see cref="SameAs"/> (the list makes record equality by reference).
/// </summary>
public sealed partial record FailureSignature(int? ExitCode, bool TimedOut, int EntryIndex, IReadOnlyList<string> Lines)
{
    /// <summary>Last non-empty lines kept. No framework failure markers are searched for (BLUEPRINT principle 8).</summary>
    public const int MaxLines = 20;

    /// <summary>SHA-256 of the canonical form; stable across processes, so the caller can persist it (DLV-036).</summary>
    public string Key
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"exit={ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}\n");
            sb.Append(CultureInfo.InvariantCulture, $"timeout={TimedOut}\nentry={EntryIndex}\n");
            foreach (var line in Lines)
            {
                sb.Append(line.Replace("\n", " ", StringComparison.Ordinal)).Append('\n');
            }
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
    }

    public bool SameAs(FailureSignature? other) => other is not null && other.Key == Key;

    /// <summary>Builds the signature from the (redacted) output tail of the failed run.</summary>
    public static FailureSignature From(int? exitCode, bool timedOut, int entryIndex, string output) =>
        new(timedOut ? null : exitCode, timedOut, entryIndex, NormalizeLines(output));

    /// <summary>The last <see cref="MaxLines"/> non-empty lines, each passed through <see cref="NormalizeLine"/>.</summary>
    public static IReadOnlyList<string> NormalizeLines(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split('\n').Select(NormalizeLine).Where(l => l.Length > 0).ToList();
        return lines.Count <= MaxLines ? lines : lines[^MaxLines..];
    }

    /// <summary>
    /// DLV-034 noise removal, most specific first: GUIDs, temp paths, timestamps, ports, durations, hex addresses. Any noise
    /// that survives only makes two failures look different, which is the safe direction.
    /// </summary>
    public static string NormalizeLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var r = Guid().Replace(line.Trim(), "<guid>");
        r = UnixTemp().Replace(r, "$1<tmp>");
        r = WindowsTemp().Replace(r, "$1<tmp>");
        r = DateTime().Replace(r, "<time>");
        r = ClockTime().Replace(r, "<time>");
        r = Port().Replace(r, "$1:<port>");
        r = Duration().Replace(r, "<duration>");
        r = HexAddress().Replace(r, "<addr>");
        return r;
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Guid();

    /// <summary>The variable part under <c>/tmp/</c>, <c>/var/tmp/</c> and macOS <c>/var/folders/xx/yyy/T/</c>.</summary>
    [GeneratedRegex(@"((?:/var)?/tmp/|/var/folders/[^/\s]+/[^/\s]+/T/)[^/\s""':]+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex UnixTemp();

    /// <summary>The variable part under any <c>\Temp\</c> or <c>\Tmp\</c> folder (either separator).</summary>
    [GeneratedRegex(@"([\\/]Te?mp[\\/])[^\\/\s""':]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex WindowsTemp();

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?)?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DateTime();

    [GeneratedRegex(@"\b\d{1,2}:\d{2}:\d{2}(?:[.,]\d+)?\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ClockTime();

    /// <summary>
    /// A port only after <c>localhost</c>, an IPv4 address, a bracketed IPv6 address or a URL authority, never after
    /// any name, so <c>Foo.cs:42</c> keeps its line number (erasing it would make two failures look the same).
    /// </summary>
    [GeneratedRegex(@"(\blocalhost|\b\d{1,3}(?:\.\d{1,3}){3}|\[[0-9A-Fa-f.]*:[0-9A-Fa-f:.]*\]|://[^/\s:@\[\]]+):\d{1,5}\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Port();

    [GeneratedRegex(@"\b\d+(?:[.,]\d+)?\s?(?:ns|us|µs|ms|s|sec|secs|seconds?|m|min|mins|minutes?|h)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Duration();

    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HexAddress();
}
