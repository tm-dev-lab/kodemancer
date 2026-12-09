using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>Lexical path rules (LTP-040). Pure string checks, so Windows forms are testable on any OS.</summary>
public static class PathRules
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly System.Buffers.SearchValues<char> WindowsInvalid = System.Buffers.SearchValues.Create("<>\"|?*");

    /// <summary>
    /// Validates a model-supplied relative path and returns it as <c>/</c>-joined components
    /// (or <c>.</c> for the root). Both <c>/</c> and <c>\</c> are separators on every OS.
    /// </summary>
    public static Result<string, string> Normalize(string? raw, bool windows)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Fail("path is empty");
        }
        if (raw.Contains('\0', StringComparison.Ordinal) || raw.Any(char.IsControl))
        {
            return Fail("path contains control characters");
        }
        var s = raw.Replace('\\', '/');
        if (s.StartsWith("//", StringComparison.Ordinal))
        {
            return Fail($"`{raw}` is a UNC or device path; use a path relative to the workspace");
        }
        if (s.StartsWith('/'))
        {
            return Fail($"`{raw}` is absolute; use a path relative to the workspace");
        }
        if (s.Length >= 2 && char.IsAsciiLetter(s[0]) && s[1] == ':')
        {
            return Fail($"`{raw}` has a drive prefix; use a path relative to the workspace");
        }
        var parts = new List<string>();
        foreach (var segment in s.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var c = segment;
            if (windows && c is not "." and not "..")
            {
                // Win32 drops trailing dots and spaces, so `a.txt.` names `a.txt`.
                c = c.TrimEnd('.', ' ');
                if (c.Length == 0)
                {
                    return Fail($"`{raw}` has an empty component after trimming dots and spaces");
                }
            }
            if (c == ".")
            {
                continue;
            }
            if (c == "..")
            {
                return Fail($"`{raw}` is outside the workspace (`..` is not allowed)");
            }
            if (c.Contains(':', StringComparison.Ordinal))
            {
                return Fail($"`{raw}` contains `:` (drive forms and alternate data streams are not allowed)");
            }
            if (windows)
            {
                if (c.IndexOfAny(WindowsInvalid) >= 0)
                {
                    return Fail($"`{raw}` contains a character Windows does not allow in names");
                }
                var stem = c.Split('.')[0].TrimEnd(' ');
                if (Reserved.Contains(stem))
                {
                    return Fail($"`{raw}` uses the reserved device name `{stem}`");
                }
            }
            parts.Add(c);
        }
        return Result.Ok<string, string>(parts.Count == 0 ? "." : string.Join('/', parts));
    }

    /// <summary>True when <paramref name="path"/> equals <paramref name="root"/> or lies under it.</summary>
    public static bool IsUnder(string root, string path, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(path);
        var cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var r = Path.TrimEndingDirectorySeparator(root);
        var p = Path.TrimEndingDirectorySeparator(path);
        return string.Equals(r, p, cmp)
            || (p.StartsWith(r, cmp) && p.Length > r.Length && IsSeparator(p[r.Length]));
    }

    /// <summary>LTP-041 fixed exclusion: any <c>.git</c> component, case-insensitively.</summary>
    public static bool HasGitComponent(string relative) =>
        relative.Split('/', '\\').Any(c => c.Equals(".git", StringComparison.OrdinalIgnoreCase));

    private static Result<string, string> Fail(string message) => Result.Fail<string, string>(message);

    private static bool IsSeparator(char c) => c == '/' || c == '\\';
}
