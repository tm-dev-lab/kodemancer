using System.Text;
using System.Text.RegularExpressions;
using Kodemancer.Core.Agents;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>One citation the reviewed tree contradicts; <paramref name="Where"/> is <c>criterion N</c> or <c>finding F-NN</c>.</summary>
public sealed record CitationProblem(string Where, string Citation, string Reason);

/// <param name="InvalidCriteria">Met criteria whose evidence failed: after the one re-ask they are unverified, so not met (RPL-038).</param>
public sealed record EvidenceCheckResult(IReadOnlyList<int> InvalidCriteria, IReadOnlyList<CitationProblem> Problems)
{
    public bool Clean => Problems.Count == 0;
}

/// <summary>The files of the reviewed commit: paths plus a line counter (null for binary or unreadable files).</summary>
public sealed class CitedTree(IReadOnlyCollection<string> paths, Func<string, int?> lineCount)
{
    private readonly List<string> _paths = paths.Select(ReviewPaths.Normalize).ToList();

    /// <summary>Tree files the cited path names by segment suffix (DLV-055).</summary>
    public IReadOnlyList<string> Match(string cited)
    {
        var c = ReviewPaths.Normalize(cited).TrimStart('/');
        return c.Length == 0 ? [] : _paths.Where(p => ReviewPaths.EndsWithSegments(p, c)).ToList();
    }

    public int? Lines(string path) => lineCount(path);
}

/// <summary>
/// DLV-055 / RPL-038: every path cited as evidence of a met criterion, and every finding location, checked against the
/// reviewed commit's tree by path suffix. Pure. Decisions (M2-09): the tree only, not the worktree disk, since the
/// reviewed SHA is fixed (ignored or generated files are not evidence of committed work); a met criterion that cites no
/// file (proven by the proof output) is not checked; a citation that matches no file and does not look like a path
/// (URL, glob, digest, IP, MIME type, package or image coordinate, absolute route) is skipped.
/// </summary>
public static partial class EvidenceCheck
{
    public static EvidenceCheckResult Check(ReviewerVerdict verdict, CitedTree tree)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(tree);
        var problems = new List<CitationProblem>();
        var invalid = new List<int>();
        foreach (var c in verdict.Criteria.Where(c => c.Status == CriterionStatus.Met))
        {
            var where = $"criterion {c.Id}";
            var before = problems.Count;
            if (c.Evidence.Text.Contains(LoopMessages.UnverifiedStepLimit, StringComparison.Ordinal))
            {
                problems.Add(new(where, c.Evidence.Text, "marked as not verified before the step limit (LTP-005)"));
            }
            var existing = 0;
            var checkable = 0;
            foreach (var r in c.Evidence.Refs)
            {
                switch (Cite(tree, where, Split(r.Path, r.StartLine, r.EndLine), problems))
                {
                    case Found.Yes:
                        existing++;
                        checkable++;
                        break;
                    case Found.No:
                        checkable++;
                        break;
                }
            }
            if (checkable > 0 && existing == 0 && problems.Count == before)
            {
                problems.Add(new(where, string.Join(", ", c.Evidence.Refs.Select(r => r.Path)), "none of the cited files exists in the reviewed commit"));
            }
            if (problems.Count > before)
            {
                invalid.Add(c.Id);
            }
        }
        foreach (var f in verdict.Findings)
        {
            var cited = Split(f.Location.Path, f.Location.Line, f.Location.Line);
            // RPL-038: a missing file without a line is a legitimate finding ("this file should exist").
            if (cited.Start is not null)
            {
                Cite(tree, $"finding {f.Id}", cited, problems);
            }
        }
        return new(invalid, problems);
    }

    /// <summary>The one re-ask (DLV-055): a model prompt listing what the tree contradicts.</summary>
    public static string ReAsk(IReadOnlyList<CitationProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var sb = new StringBuilder("These citations do not match the reviewed commit:\n");
        foreach (var p in problems.Take(20))
        {
            sb.Append("- ").Append(p.Where).Append(": ").Append(p.Citation).Append(" (").Append(p.Reason).Append(")\n");
        }
        return sb.Append("Check them with the tools and resend the whole verdict JSON object with corrected evidence. ")
            .Append("A criterion whose evidence still does not match counts as not met.").ToString();
    }

    private enum Found
    {
        Yes,
        No,
        Skipped,
    }

    private sealed record Cited(string Path, int? Start, int? End)
    {
        public override string ToString() =>
            Start is null ? Path : End is { } e && e != Start ? $"{Path}:{Start}-{e}" : $"{Path}:{Start}";
    }

    private static Found Cite(CitedTree tree, string where, Cited cited, List<CitationProblem> problems)
    {
        var matches = tree.Match(cited.Path);
        if (matches.Count == 0)
        {
            if (NotAPath(cited.Path))
            {
                return Found.Skipped;
            }
            if (cited.Start is not null)
            {
                problems.Add(new(where, cited.ToString(), "file does not exist in the reviewed commit"));
            }
            return Found.No;
        }
        if (cited.Start is { } start && cited.End is { } end)
        {
            var lengths = matches.Select(tree.Lines).ToList();
            if (start < 1 || end < 1 || start > end)
            {
                problems.Add(new(where, cited.ToString(), "invalid line range (lines start at 1 and the start cannot follow the end)"));
            }
            else if (lengths.All(l => l is { } count && Math.Max(start, end) > count))
            {
                problems.Add(new(where, cited.ToString(), $"line is past the end of the file ({lengths.Max()} lines)"));
            }
        }
        return Found.Yes;
    }

    /// <summary>
    /// M2-09 review F-01: a trailing <c>::symbol</c> and a line inside the path (<c>a.cs:42</c>, <c>a.cs:42:5</c>,
    /// <c>a.cs:L42</c>, <c>a.cs:3-9</c>) are split off; separate start and end lines win over embedded ones.
    /// </summary>
    private static Cited Split(string path, int? start, int? end)
    {
        var symbol = path.IndexOf("::", StringComparison.Ordinal);
        if (symbol > 0)
        {
            path = path[..symbol];
        }
        var m = LineSuffix().Match(path);
        if (m.Success && int.TryParse(m.Groups[2].Value, out var s))
        {
            path = m.Groups[1].Value;
            start ??= s;
            end ??= m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var e) ? e : start;
        }
        return new(path, start ?? end, end ?? start);
    }

    /// <summary>
    /// Not a file path, so skipped when nothing matches. The colon rule applies only when the part before the first colon
    /// has no <c>/</c> and no extension (<c>node:20</c>), never to a drive-letter path (a path, invalid as absolute).
    /// </summary>
    private static bool NotAPath(string p)
    {
        var colon = p.IndexOf(':', StringComparison.Ordinal);
        var beforeColon = colon > 0 ? p[..colon] : null;
        return p.Contains("://", StringComparison.Ordinal) || p.IndexOfAny(['*', '?', '{', '@']) >= 0
            || (p.StartsWith('/') && !Extension().IsMatch(p))
            || (beforeColon is not null && !Drive().IsMatch(p) && !beforeColon.Contains('/', StringComparison.Ordinal) && !Extension().IsMatch(beforeColon))
            || Coordinate().IsMatch(p) || Token().IsMatch(p) || Mime().IsMatch(p);
    }

    [GeneratedRegex(@"^(.+?):L?(\d+)(?:-L?(\d+)|:\d+)?$")]
    private static partial Regex LineSuffix();

    [GeneratedRegex(@"\.[A-Za-z0-9]+$")]
    private static partial Regex Extension();

    [GeneratedRegex(@"^[A-Za-z]:[\\/]")]
    private static partial Regex Drive();

    /// <summary>Package coordinates: <c>group:artifact:version</c>.</summary>
    [GeneratedRegex(@"^[\w.-]+(:[\w.-]+){2,}$")]
    private static partial Regex Coordinate();

    /// <summary>Digests, hex ids and IPv4 addresses.</summary>
    [GeneratedRegex(@"^(sha\d*:)?[0-9a-fA-F]{7,}$|^\d{1,3}(\.\d{1,3}){3}(:\d+)?$")]
    private static partial Regex Token();

    [GeneratedRegex(@"^(application|text|image|audio|video|font|multipart)/[\w.+-]+$")]
    private static partial Regex Mime();
}
