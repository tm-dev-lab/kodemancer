using System.Globalization;
using Kodemancer.Core.Git;

namespace Kodemancer.Presentation.Review;

/// <summary>What one diff row is: a hunk line (<c>@@ -1,8 +1,21 @@</c>), an unchanged, added or removed line, or nothing (side-by-side filler).</summary>
public enum DiffRowKind
{
    Hunk,
    Context,
    Added,
    Removed,
    Blank,
}

/// <summary>One row of the unified view: both line numbers (empty when the side has none), the sign and the text, as drawn.</summary>
public sealed record DiffRow(DiffRowKind Kind, string OldNumber, string NewNumber, string Sign, string Text);

/// <summary>One row of the side-by-side view: the old line on the left, the new one on the right (either may be blank).</summary>
public sealed record SideRow(DiffRowKind LeftKind, string LeftNumber, string LeftText, DiffRowKind RightKind, string RightNumber, string RightText);

/// <summary>How a file is shown: its lines, or a plain sentence instead (not text, too large, nothing but a mode change).</summary>
public enum DiffFileShape
{
    Text,
    Binary,
    TooLarge,
    NoLines,
}

/// <summary>One changed file: its path, its <c>+/-</c> counts, and its rows for both views (empty unless <see cref="Shape"/> is Text).</summary>
public sealed record DiffFile(string Path, string? OldPath, string Status, int Added, int Deleted, DiffFileShape Shape,
    IReadOnlyList<DiffRow> Unified, IReadOnlyList<SideRow> SideBySide);

/// <summary>Every changed file shown, the totals, and how many files were left out (past <see cref="DiffBuilder.MaxFiles"/>).</summary>
public sealed record DiffSet(IReadOnlyList<DiffFile> Files, int Added, int Deleted, int HiddenFiles)
{
    public static DiffSet Empty { get; } = new([], 0, 0, 0);
}

/// <summary>
/// M3-12: the native diff view's model (principle 8: no syntax colouring, so no language list). Built from LibGit2Sharp's
/// patches (<see cref="GitTreeReader.ThreeDotDiff"/>, M2-01: Git only through Core) into rows the view virtualizes. Off the UI
/// thread, and bounded: a file with more changed lines than <see cref="MaxChangedLines"/> is counted but not parsed, a binary
/// file is named, and past <see cref="MaxFiles"/> files the rest are counted only (an honest sentence, never a frozen window).
/// </summary>
public static class DiffBuilder
{
    /// <summary>Changed lines (added plus removed) a file may have and still be shown line by line.</summary>
    public const int MaxChangedLines = 5_000;

    /// <summary>Files shown; the rest are counted in <see cref="DiffSet.HiddenFiles"/> and in the totals.</summary>
    public const int MaxFiles = 300;

    /// <summary>A line longer than this (minified code, data) is cut with an ellipsis: one row never holds megabytes of text.</summary>
    public const int MaxLineLength = 2_000;

    /// <summary>The rows of every file, in path order; <paramref name="hide"/> leaves out paths that are not the work (the receipt).</summary>
    public static DiffSet Build(IReadOnlyList<FileDiff> files, Func<string, bool> hide)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(hide);
        var shown = files.Where(f => !hide(f.Path)).ToList();
        var built = shown.Take(MaxFiles).Select(File).ToList();
        return new DiffSet(built, shown.Sum(f => f.Added), shown.Sum(f => f.Deleted), Math.Max(0, shown.Count - MaxFiles));
    }

    public static DiffFile File(FileDiff diff)
    {
        ArgumentNullException.ThrowIfNull(diff);
        DiffFile Without(DiffFileShape shape) => new(diff.Path, diff.OldPath, diff.Status, diff.Added, diff.Deleted, shape, [], []);
        if (diff.Binary)
            return Without(DiffFileShape.Binary);
        if (diff.Added + diff.Deleted > MaxChangedLines)
            return Without(DiffFileShape.TooLarge);
        var unified = Parse(diff.Patch);
        return unified.Count == 0 ? Without(DiffFileShape.NoLines)
            : new DiffFile(diff.Path, diff.OldPath, diff.Status, diff.Added, diff.Deleted, DiffFileShape.Text, unified, Pair(unified));
    }

    /// <summary>The unified rows of one file's patch text: headers before the first hunk and "\ No newline" markers are left out.</summary>
    public static IReadOnlyList<DiffRow> Parse(string patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var rows = new List<DiffRow>();
        int oldLine = 0, newLine = 0;
        var inHunk = false;
        foreach (var raw in patch.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.StartsWith("@@", StringComparison.Ordinal) && HunkStart(line) is { } start)
            {
                (oldLine, newLine, inHunk) = (start.Old, start.New, true);
                rows.Add(new DiffRow(DiffRowKind.Hunk, "", "", "", Clip(line)));
                continue;
            }
            if (!inHunk || line.Length == 0 || line[0] == '\\')
                continue; // headers (diff, index, ---, +++), the split's empty tail, "\ No newline at end of file"
            switch (line[0])
            {
                case '+':
                    rows.Add(new DiffRow(DiffRowKind.Added, "", Num(newLine++), "+", Clip(line[1..])));
                    break;
                case '-':
                    rows.Add(new DiffRow(DiffRowKind.Removed, Num(oldLine++), "", "-", Clip(line[1..])));
                    break;
                case ' ':
                    rows.Add(new DiffRow(DiffRowKind.Context, Num(oldLine++), Num(newLine++), "", Clip(line[1..])));
                    break;
                default:
                    inHunk = false; // the next file's header in a combined patch
                    break;
            }
        }
        return rows;
    }

    private static string Clip(string text) => text.Length <= MaxLineLength ? text : string.Concat(text.AsSpan(0, MaxLineLength), "…");

    /// <summary>
    /// Side by side: unchanged lines on both sides; within a change, the removed lines pair with the added lines that follow
    /// them, one for one, and the longer side runs on against blanks.
    /// </summary>
    public static IReadOnlyList<SideRow> Pair(IReadOnlyList<DiffRow> unified)
    {
        ArgumentNullException.ThrowIfNull(unified);
        var rows = new List<SideRow>(unified.Count);
        var removed = new List<DiffRow>();
        var added = new List<DiffRow>();
        void Flush()
        {
            for (var i = 0; i < Math.Max(removed.Count, added.Count); i++)
            {
                var left = i < removed.Count ? removed[i] : null;
                var right = i < added.Count ? added[i] : null;
                rows.Add(new SideRow(left is null ? DiffRowKind.Blank : DiffRowKind.Removed, left?.OldNumber ?? "", left?.Text ?? "",
                    right is null ? DiffRowKind.Blank : DiffRowKind.Added, right?.NewNumber ?? "", right?.Text ?? ""));
            }
            removed.Clear();
            added.Clear();
        }
        foreach (var row in unified)
        {
            switch (row.Kind)
            {
                case DiffRowKind.Removed when added.Count > 0:
                    Flush(); // a removal after additions starts a new change
                    removed.Add(row);
                    break;
                case DiffRowKind.Removed:
                    removed.Add(row);
                    break;
                case DiffRowKind.Added:
                    added.Add(row);
                    break;
                default:
                    Flush();
                    rows.Add(row.Kind == DiffRowKind.Hunk
                        ? new SideRow(DiffRowKind.Hunk, "", row.Text, DiffRowKind.Hunk, "", "")
                        : new SideRow(row.Kind, row.OldNumber, row.Text, row.Kind, row.NewNumber, row.Text));
                    break;
            }
        }
        Flush();
        return rows;
    }

    /// <summary>The old and new start lines of <c>@@ -a[,b] +c[,d] @@</c>; null when the line is not a hunk header.</summary>
    private static (int Old, int New)? HunkStart(string line)
    {
        var parts = line.Split(' ', 4);
        if (parts.Length < 3 || parts[1].Length < 2 || parts[2].Length < 2 || parts[1][0] != '-' || parts[2][0] != '+')
            return null;
        static int? Start(string range) =>
            int.TryParse(range.AsSpan(1, (range.IndexOf(',', StringComparison.Ordinal) is var c and > 0 ? c : range.Length) - 1),
                NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        return Start(parts[1]) is { } o && Start(parts[2]) is { } n ? (o, n) : null;
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
}
