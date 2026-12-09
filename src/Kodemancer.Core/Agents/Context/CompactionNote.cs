using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Agents.Context;

/// <summary>
/// LTP-025: the note that replaces a compacted output. An index of at most 240 bytes (plus the
/// stored path) that says what the model already saw and how to get it back.
/// </summary>
public static partial class CompactionNote
{
    public const int MaxIndexBytes = 240;
    public const int CommandBytes = 80;
    public const int LastLineBytes = 80;

    public const string OmittedSuffix = " (output omitted; repeat the call if you need it)";
    public const string StoredSuffixStart = " (output omitted; the full text is at ";

    /// <summary>LTP-023: replaces a large string argument of a successful call.</summary>
    public static string OmittedValue(string value) =>
        string.Create(CultureInfo.InvariantCulture,
            $"[value omitted from history: {OutputCap.LineCount(value)} lines, {Encoding.UTF8.GetByteCount(value)} bytes; the call already completed successfully]");

    /// <summary>The note for <paramref name="output"/>, produced by <paramref name="tool"/> called with <paramref name="argumentsJson"/> (null when unpaired).</summary>
    public static string For(string? tool, string? argumentsJson, string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var stored = StoredPath(output);
        var index = tool is null ? null : Index(tool, Args(argumentsJson), output);
        var suffix = stored is null ? OmittedSuffix : StoredSuffixStart + stored + ")";
        if (string.IsNullOrWhiteSpace(index))
        {
            var bytes = Encoding.UTF8.GetByteCount(output);
            return string.Create(CultureInfo.InvariantCulture, $"[old output omitted ({bytes} bytes)]") + suffix;
        }
        return Cut(index, MaxIndexBytes) + suffix;
    }

    /// <summary>LTP-024: an output that is already a note is never compacted again.</summary>
    public static bool IsNote(string output) =>
        output.StartsWith("[old output omitted (", StringComparison.Ordinal)
        || output.EndsWith(OmittedSuffix, StringComparison.Ordinal)
        || (output.Contains(StoredSuffixStart, StringComparison.Ordinal) && output.EndsWith(')'));

    /// <summary>LTP-024: failed calls keep their arguments: <c>error:</c> results and non-zero <c>exit:</c>.</summary>
    public static bool IsFailure(string output) =>
        output.StartsWith(ToolOutput.ErrorPrefix, StringComparison.Ordinal)
        || (output.StartsWith("exit: ", StringComparison.Ordinal) && !output.StartsWith("exit: 0\n", StringComparison.Ordinal) && output != "exit: 0");

    private static string? Index(string tool, Dictionary<string, string> args, string output) => tool switch
    {
        "read_file" when args.TryGetValue("path", out var path) => ReadIndex(path, output),
        "run_command" when args.TryGetValue("command", out var cmd) => CommandIndex(cmd, output),
        "search" or "search_code" when args.TryGetValue("pattern", out var pattern) => SearchIndex(pattern, output),
        _ => MainArg(args) is { } main ? $"{tool} {main}" : null,
    };

    private static string ReadIndex(string path, string output)
    {
        var range = RangeHeader().Match(output);
        return range.Success
            ? $"read_file {path} → {range.Value}"
            : string.Create(CultureInfo.InvariantCulture, $"read_file {path} → {OutputCap.LineCount(output)} lines");
    }

    private static string CommandIndex(string command, string output)
    {
        var exit = ExitHeader().Match(output);
        var code = exit.Success ? exit.Groups[1].Value : "?";
        var last = output.Split('\n').Select(l => l.TrimEnd('\r'))
            .LastOrDefault(l => l.Length > 0 && !IsHarnessLine(l) && !l.StartsWith("exit: ", StringComparison.Ordinal)) ?? "";
        return $"run_command `{Cut(command, CommandBytes)}` → exit {code}, last line: {Cut(last, LastLineBytes)}";
    }

    private static string SearchIndex(string pattern, string output)
    {
        var hits = output.Split('\n').Where(l => SearchHit().IsMatch(l)).ToList();
        var files = hits.Select(h => SearchHit().Match(h).Groups[1].Value).Distinct(StringComparer.Ordinal).Count();
        var limit = output.Contains("results reached]", StringComparison.Ordinal) ? " (limit reached)" : "";
        return string.Create(CultureInfo.InvariantCulture, $"search `{Cut(pattern, CommandBytes)}` → {hits.Count} matches in {files} files{limit}");
    }

    /// <summary>LTP-025: cut markers, the long-command note and the timeout guidance are not "the last line".</summary>
    private static bool IsHarnessLine(string line) =>
        line.StartsWith("[" + OutputCap.CutPrefix, StringComparison.Ordinal)
        || line.StartsWith("[… ", StringComparison.Ordinal)
        || line.StartsWith("[ran for ", StringComparison.Ordinal)
        || line.StartsWith("[the command ", StringComparison.Ordinal)
        || line.StartsWith("[output truncated", StringComparison.Ordinal)
        || line == CommandOutputFormatter.TimeoutGuidance;

    private static string? MainArg(Dictionary<string, string> args)
    {
        foreach (var key in new[] { "path", "command", "pattern", "query" })
        {
            if (args.TryGetValue(key, out var v))
            {
                return v;
            }
        }
        return args.Values.FirstOrDefault(v => v.Length <= CommandBytes);
    }

    /// <summary>The stored path from an LTP-032 cut marker, if any.</summary>
    public static string? StoredPath(string output)
    {
        var m = StoredMarker().Match(output);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static Dictionary<string, string> Args(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return map;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
                {
                    map[p.Name] = p.Value.GetString() ?? "";
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Unparseable arguments: no index, the generic note applies.
        }
        return map;
    }

    /// <summary>Cuts to at most <paramref name="maxBytes"/> UTF-8 bytes on a character boundary, flattening newlines.</summary>
    public static string Cut(string text, int maxBytes)
    {
        var flat = text.Replace('\n', ' ').Replace('\r', ' ');
        var bytes = Encoding.UTF8.GetBytes(flat);
        if (bytes.Length <= maxBytes)
        {
            return flat;
        }
        var end = OutputCap.BackToBoundary(bytes, maxBytes - 3);
        return Encoding.UTF8.GetString(bytes, 0, end) + "...";
    }

    [GeneratedRegex(@"\Alines \d+ to \d+ of \d+")]
    private static partial Regex RangeHeader();

    [GeneratedRegex(@"\Aexit: ([^\n]*)")]
    private static partial Regex ExitHeader();

    [GeneratedRegex(@"^(.+?):\d+: ")]
    private static partial Regex SearchHit();

    [GeneratedRegex(@"\) is at (.+?) and can be read by line ranges\]")]
    private static partial Regex StoredMarker();
}
