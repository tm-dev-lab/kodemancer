using System.Text;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// LTP-071 glob semantics: anchored over the whole text, <c>*</c> matches any run of characters
/// (including none), every other character is literal. Case sensitivity is the caller's choice.
/// </summary>
public static class GlobPattern
{
    /// <summary>Trims and collapses every run of whitespace to one space (LTP-071, fix F04).</summary>
    public static string NormalizeWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Anchored wildcard match; linear-time two-pointer algorithm with single backtrack point.</summary>
    public static bool IsMatch(string pattern, string text, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(text);
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && Same(pattern[p], text[t], ignoreCase))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }
        return p == pattern.Length;
    }

    /// <summary>
    /// LTP-068 embedded-code test: the pattern's literal pieces (split on <c>*</c>) appear in order
    /// somewhere in <paramref name="text"/>, case-insensitively.
    /// </summary>
    public static bool PiecesAppearInOrder(string pattern, string text)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(text);
        var pieces = pattern.Split('*', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (pieces.Length == 0)
        {
            return false;
        }
        var at = 0;
        foreach (var piece in pieces)
        {
            var found = text.IndexOf(piece, at, StringComparison.OrdinalIgnoreCase);
            // The first piece starts a word, so `--format` does not hit `format *`.
            while (found > 0 && at == 0 && (char.IsAsciiLetterOrDigit(text[found - 1]) || text[found - 1] == '-'))
            {
                found = text.IndexOf(piece, found + 1, StringComparison.OrdinalIgnoreCase);
            }
            if (found < 0)
            {
                return false;
            }
            at = found + piece.Length;
        }
        return true;
    }

    private static bool Same(char a, char b, bool ignoreCase) =>
        a == b || (ignoreCase && char.ToLowerInvariant(a) == char.ToLowerInvariant(b));
}
