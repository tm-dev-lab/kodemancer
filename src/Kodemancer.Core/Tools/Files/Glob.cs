namespace Kodemancer.Core.Tools.Files;

/// <summary>
/// LTP-042 globs over <c>/</c>-joined relative paths: <c>**</c> is zero or more whole segments,
/// <c>*</c> any run within a segment, everything else literal. A glob without <c>/</c> matches the
/// file name in any directory (it is read as <c>**/glob</c>).
/// </summary>
public static class Glob
{
    public static bool IsMatch(string glob, string relativePath, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(glob);
        ArgumentNullException.ThrowIfNull(relativePath);
        var g = glob.Replace('\\', '/');
        if (!g.Contains('/', StringComparison.Ordinal))
        {
            g = "**/" + g;
        }
        var pattern = g.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var path = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Segments(pattern, 0, path, 0, ignoreCase);
    }

    private static bool Segments(string[] pattern, int pi, string[] path, int si, bool ignoreCase)
    {
        if (pi == pattern.Length)
        {
            return si == path.Length;
        }
        if (pattern[pi] == "**")
        {
            for (var skip = si; skip <= path.Length; skip++)
            {
                if (Segments(pattern, pi + 1, path, skip, ignoreCase))
                {
                    return true;
                }
            }
            return false;
        }
        return si < path.Length
            && Segment(pattern[pi], 0, path[si], 0, ignoreCase)
            && Segments(pattern, pi + 1, path, si + 1, ignoreCase);
    }

    private static bool Segment(string p, int pi, string s, int si, bool ignoreCase)
    {
        while (pi < p.Length)
        {
            if (p[pi] == '*')
            {
                for (var k = si; k <= s.Length; k++)
                {
                    if (Segment(p, pi + 1, s, k, ignoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }
            if (si >= s.Length || !CharEquals(p[pi], s[si], ignoreCase))
            {
                return false;
            }
            pi++;
            si++;
        }
        return si == s.Length;
    }

    private static bool CharEquals(char a, char b, bool ignoreCase) =>
        a == b || (ignoreCase && char.ToUpperInvariant(a) == char.ToUpperInvariant(b));
}
