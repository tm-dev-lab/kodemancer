namespace Kodemancer.Presentation.Finish;

/// <summary>How a line of one side reads against the version both started from.</summary>
public enum DiffMark
{
    Same,
    Added,
    Removed,
}

/// <summary>One line of "the part you both changed" (gap3/SameFile 2): its text and whether that side added or removed it.</summary>
public sealed record DiffLine(string Text, DiffMark Mark)
{
    public bool IsAdded => Mark == DiffMark.Added;

    public bool IsRemoved => Mark == DiffMark.Removed;

    /// <summary>What Narrator reads: the text, then "added" or "removed".</summary>
    public string AutomationName => Mark switch
    {
        DiffMark.Added => Text + ", " + SameFileText.AddedTag,
        DiffMark.Removed => Text + ", " + SameFileText.RemovedTag,
        _ => Text,
    };
}

/// <summary>One side's change: the lines around it, and how many lines it added and removed.</summary>
public sealed record SideChange(IReadOnlyList<DiffLine> Lines, int Added, int Removed);

/// <summary>
/// M3-39: a plain line diff (longest common subsequence) of one side against the version both started from, cut to the part that
/// changed with a few lines around it. Only for showing; the join itself is the engine's. Too long a file gives null (not shown).
/// </summary>
public static class LineDiff
{
    /// <summary>Lines kept before the first change and after the last one.</summary>
    public const int Context = 3;

    /// <summary>The largest table the diff builds (lines of one side times lines of the other).</summary>
    public const long MaxCells = 4_000_000;

    public static SideChange? Side(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = Lines(before);
        var b = Lines(after);
        if ((long)a.Length * b.Length > MaxCells)
            return null;
        var all = Diff(a, b);
        var first = all.FindIndex(l => l.Mark != DiffMark.Same);
        if (first < 0)
            return new SideChange([], 0, 0);
        var last = all.FindLastIndex(l => l.Mark != DiffMark.Same);
        var from = Math.Max(0, first - Context);
        var to = Math.Min(all.Count - 1, last + Context);
        return new SideChange(all.GetRange(from, to - from + 1), all.Count(l => l.Mark == DiffMark.Added), all.Count(l => l.Mark == DiffMark.Removed));
    }

    /// <summary>The text's lines without their line ends (CRLF or LF); a last empty line after a final line end is not a line.</summary>
    public static string[] Lines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            return [];
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    private static List<DiffLine> Diff(string[] a, string[] b)
    {
        var n = a.Length;
        var m = b.Length;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        }
        var result = new List<DiffLine>(n + m);
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                result.Add(new DiffLine(b[y], DiffMark.Same));
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1])
                result.Add(new DiffLine(a[x++], DiffMark.Removed));
            else
                result.Add(new DiffLine(b[y++], DiffMark.Added));
        }
        while (x < n)
            result.Add(new DiffLine(a[x++], DiffMark.Removed));
        while (y < m)
            result.Add(new DiffLine(b[y++], DiffMark.Added));
        return result;
    }
}
