using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>Result of a successful edit: the new text and the edited span in it (char offsets).</summary>
public sealed record PatchResult(string Text, int EditStart, int EditEnd);

/// <summary>
/// Snippet replacement shared by str_replace and apply_patch: exact first, then line-tolerant
/// (LTP-046), with the replacement's line endings matched to the file (LTP-047).
/// </summary>
public static class PatchEngine
{
    public static Result<PatchResult, string> Apply(string text, string old, string replacement, bool replaceAll, string relative)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(replacement);
        if (old.Length == 0)
        {
            return "`old` must not be empty";
        }
        var exact = Occurrences(text, old);
        if (replaceAll)
        {
            return exact.Count == 0 ? NotFound(relative) : ReplaceSpans(text, exact.Select(i => (i, i + old.Length)).ToList(), replacement);
        }
        if (exact.Count > 1)
        {
            return Ambiguous(exact.Count, relative);
        }
        if (exact.Count == 1)
        {
            return ReplaceSpans(text, [(exact[0], exact[0] + old.Length)], replacement);
        }
        return Tolerant(text, old, replacement, relative);
    }

    private static Result<PatchResult, string> Tolerant(string text, string old, string replacement, string relative)
    {
        var normalized = old.Replace("\r\n", "\n", StringComparison.Ordinal);
        var endsWithNewline = normalized.EndsWith('\n');
        var oldLines = (endsWithNewline ? normalized[..^1] : normalized).Split('\n').Select(l => l.TrimEnd()).ToArray();
        if (oldLines.All(l => l.Length == 0))
        {
            return NotFound(relative);
        }
        var lines = LineSpans(text);
        var matches = new List<int>();
        for (var i = 0; i + oldLines.Length <= lines.Count; i++)
        {
            var ok = true;
            for (var k = 0; k < oldLines.Length && ok; k++)
            {
                var (s, contentEnd, _) = lines[i + k];
                ok = text.AsSpan(s, contentEnd - s).TrimEnd().SequenceEqual(oldLines[k]);
            }
            if (ok)
            {
                matches.Add(i);
            }
        }
        if (matches.Count > 1)
        {
            return Ambiguous(matches.Count, relative);
        }
        if (matches.Count == 0)
        {
            return NotFound(relative);
        }
        var first = lines[matches[0]];
        var last = lines[matches[0] + oldLines.Length - 1];
        // LTP-047: without a trailing newline in `old`, the matched last line keeps its own ending.
        var end = endsWithNewline ? last.LineEnd : last.ContentEnd;
        return ReplaceSpans(text, [(first.Start, end)], replacement);
    }

    private static PatchResult ReplaceSpans(string text, List<(int Start, int End)> spans, string replacement)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        var cursor = 0;
        var editStart = -1;
        var editEnd = 0;
        foreach (var (start, end) in spans)
        {
            builder.Append(text, cursor, start - cursor);
            var adapted = MatchEol(replacement, text.AsSpan(start, end - start), text);
            if (editStart < 0)
            {
                editStart = builder.Length;
            }
            builder.Append(adapted);
            editEnd = builder.Length;
            cursor = end;
        }
        builder.Append(text, cursor, text.Length - cursor);
        return new PatchResult(builder.ToString(), editStart, editEnd);
    }

    /// <summary>
    /// LTP-047: CRLF when the matched region has <c>\r\n</c>; LF when it has a bare <c>\n</c>; with no
    /// newline in the region, the file's style.
    /// </summary>
    internal static string MatchEol(string replacement, ReadOnlySpan<char> region, string file)
    {
        bool crlf;
        if (region.Contains("\r\n", StringComparison.Ordinal))
        {
            crlf = true;
        }
        else if (region.Contains('\n'))
        {
            crlf = false;
        }
        else
        {
            crlf = file.Contains("\r\n", StringComparison.Ordinal);
        }
        var lf = replacement.Replace("\r\n", "\n", StringComparison.Ordinal);
        return crlf ? lf.Replace("\n", "\r\n", StringComparison.Ordinal) : lf;
    }

    /// <summary>Lines as (start, end of content without the EOL, end including the EOL).</summary>
    internal static List<(int Start, int ContentEnd, int LineEnd)> LineSpans(string text)
    {
        var result = new List<(int, int, int)>();
        var start = 0;
        while (start < text.Length)
        {
            var nl = text.IndexOf('\n', start);
            if (nl < 0)
            {
                result.Add((start, text.Length, text.Length));
                break;
            }
            var contentEnd = nl > start && text[nl - 1] == '\r' ? nl - 1 : nl;
            result.Add((start, contentEnd, nl + 1));
            start = nl + 1;
        }
        return result;
    }

    private static List<int> Occurrences(string text, string old)
    {
        var found = new List<int>();
        var i = text.IndexOf(old, StringComparison.Ordinal);
        while (i >= 0)
        {
            found.Add(i);
            i = text.IndexOf(old, i + old.Length, StringComparison.Ordinal);
        }
        return found;
    }

    private static string NotFound(string relative) =>
        $"snippet not found in {relative}; re-read the file (read_file with start_line) and include 3 lines of context before and after";

    private static string Ambiguous(int count, string relative) =>
        $"{count} occurrences in {relative}; include more context to make it unique or use replace_all";
}
