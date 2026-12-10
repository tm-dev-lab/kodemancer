using System.Text.RegularExpressions;

namespace Kodemancer.Core.Delivery;

/// <summary>Reads the <c>## </c> sections and numbered lists of a spec or task body; fenced code is never structure.</summary>
internal static partial class MarkdownSections
{
    /// <summary>Section title (case-insensitive) → trimmed text. The first occurrence of a title wins.</summary>
    public static IReadOnlyDictionary<string, string> Split(string body)
    {
        var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? title = null;
        var text = new List<string>();
        foreach (var (line, fenced) in Lines(body))
        {
            if (!fenced && line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                title = line[3..].Trim();
                continue;
            }
            text.Add(line);
        }
        Close();
        return sections;

        void Close()
        {
            if (title is not null)
            {
                sections.TryAdd(title, string.Join('\n', text).Trim());
            }
            text.Clear();
        }
    }

    /// <summary>
    /// Numbered list items (<c>1. text</c> or <c>1) text</c>; with <paramref name="globalRefs"/> also <c>G1. text</c>
    /// or <c>G1: text</c>). A following non-blank, non-item line continues the item.
    /// </summary>
    public static IReadOnlyList<(int Number, string Text)> NumberedItems(string section, bool globalRefs = false)
    {
        var items = new List<(int Number, string Text)>();
        foreach (var (line, fenced) in Lines(section))
        {
            if (fenced || string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var m = (globalRefs ? GlobalItem() : Item()).Match(line);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n))
            {
                items.Add((n, m.Groups[2].Value.Trim()));
            }
            else if (items.Count > 0)
            {
                items[^1] = (items[^1].Number, items[^1].Text + " " + line.Trim());
            }
        }
        return items;
    }

    private static IEnumerable<(string Line, bool Fenced)> Lines(string text)
    {
        var fenced = false;
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var t = raw.TrimStart();
            if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                yield return (raw, true);
                continue;
            }
            yield return (raw, fenced);
        }
    }

    [GeneratedRegex(@"^\s{0,3}(\d{1,3})[.)]\s+(.*)$")]
    private static partial Regex Item();

    [GeneratedRegex(@"^\s{0,3}G?(\d{1,3})[.):]\s+(.*)$")]
    private static partial Regex GlobalItem();
}
