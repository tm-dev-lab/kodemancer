namespace Kodemancer.Core.Permissions;

/// <summary>Where a command runs, for the LTP-082 path facts.</summary>
/// <param name="Root">Canonical workspace root; null when unknown (every absolute path is then a doubt).</param>
/// <param name="WorkingDirectory">Working directory relative to the root (<c>.</c> for the root).</param>
/// <param name="Windows">Apply Windows path rules (case-insensitive, drive letters, 8.3 names, <c>/flag</c> options).</param>
public sealed record CommandLocation(string? Root, string WorkingDirectory, bool Windows)
{
    /// <summary>Nothing known: the command runs at an unknown root.</summary>
    public static CommandLocation Unknown { get; } = new(null, ".", false);
}

/// <summary>What a path candidate means for Full auto (LTP-082).</summary>
public enum PathFact
{
    None,

    /// <summary>Inside <c>.git</c> or <c>.kodemancer</c>, or a Windows 8.3 alias that may name one: human.</summary>
    Protected,

    /// <summary>The root itself or one of its ancestors (so an ancestor of a protected folder): judge.</summary>
    CoversRoot,

    /// <summary>An absolute path that cannot be placed inside the root: judge.</summary>
    Unresolved,
}

/// <summary>
/// LTP-082 lexical path facts. Arguments were already resolved inside the root with links followed
/// (LTP-054, <c>ArgumentRules</c>), so what is left is placement: relative candidates are joined to
/// the working directory, absolute ones are compared against the root, and both are checked for
/// protected components (LTP-041) and root cover.
/// </summary>
public static class PathFacts
{
    /// <summary>
    /// Protected names (LTP-082, LTP-041, market audit): repository metadata, the app's settings, and files that
    /// run code on the user's machine outside the agent (editor tasks, git hooks, submodule URLs). Writes there go
    /// to the human. Multi-segment entries (<c>.github/workflows</c>) are in <see cref="ProtectedPaths"/>.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedFolders =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", ".kodemancer", ".vscode", ".husky", ".gitmodules" };

    /// <summary>Protected entries of more than one segment: CI workflows run code with the repository's secrets.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> ProtectedPaths = [[".github", "workflows"]];

    /// <summary>LTP-082: a working directory inside a protected folder sends every command to the human.</summary>
    public static bool IsProtectedWorkingDirectory(CommandLocation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return HasProtected(Segments(where.WorkingDirectory).ToList(), where.Windows);
    }

    /// <summary>LTP-082 candidates: the whole token, the value of <c>--opt=</c>/<c>VAR=</c>, a short option's attached value.</summary>
    public static IEnumerable<string> Candidates(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        yield return token;
        var eq = token.IndexOf('=', StringComparison.Ordinal);
        if (eq >= 0)
        {
            yield return token[(eq + 1)..];
        }
        if (token.Length > 2 && token[0] == '-' && token[1] != '-')
        {
            yield return token[2..];
        }
    }

    /// <summary>The fact for one candidate; <paramref name="argument"/> is false for the program token (protected check only).</summary>
    public static PathFact Of(string value, CommandLocation where, bool argument = true)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(where);
        if (value.Length == 0 || value is "/dev/null")
        {
            return PathFact.None;
        }
        if (HasProtected(Segments(value).ToList(), where.Windows))
        {
            return PathFact.Protected;
        }
        if (!argument || value.StartsWith('-') || (where.Windows && value.Equals("NUL", StringComparison.OrdinalIgnoreCase)))
        {
            return PathFact.None;
        }
        if (where.Windows && value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal))
        {
            // Windows option syntax `/flag` or `/flag:value` (LTP-054 Windows note); the value is a candidate.
            var colon = value.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? value : value[..colon];
            if (name.Length > 1 && name.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '?'))
            {
                return colon < 0 ? PathFact.None : Of(value[(colon + 1)..], where);
            }
            return PathFact.Unresolved;
        }
        if (IsAbsolute(value))
        {
            return Absolute(value, where);
        }
        if (!value.StartsWith('.') && !value.Contains('/', StringComparison.Ordinal) && !value.Contains('\\', StringComparison.Ordinal))
        {
            // A bare word names an entry of the working directory: never the root or above.
            return PathFact.None;
        }
        var resolved = new List<string>();
        foreach (var s in Segments(where.WorkingDirectory).Concat(Segments(value)))
        {
            if (s == "..")
            {
                if (resolved.Count == 0)
                {
                    return PathFact.CoversRoot;
                }
                resolved.RemoveAt(resolved.Count - 1);
                continue;
            }
            resolved.Add(s);
        }
        if (HasProtected(resolved, where.Windows))
        {
            return PathFact.Protected;
        }
        return resolved.Count == 0 ? PathFact.CoversRoot : PathFact.None;
    }

    /// <summary>
    /// LTP-041 Windows note: a protected name in any case, and on Windows the 8.3 aliases that may name it
    /// (<c>GIT~1</c>, <c>KODEMA~1</c>, <c>VSCODE~1</c>, or the hashed form <c>GI1A2B~1</c>).
    /// Other <c>~</c> words (<c>HEAD~1</c>) are not aliases of a protected folder.
    /// </summary>
    public static bool IsProtectedName(string segment, bool windows)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return ProtectedFolders.Contains(segment) || (windows && ProtectedFolders.Any(n => IsShortAliasOf(segment, n)));
    }

    /// <summary>
    /// A protected name among <paramref name="segments"/>, or a <see cref="ProtectedPaths"/> entry as consecutive
    /// segments. A path ending at the entry's parent (<c>.github</c>) also counts, since it covers the entry.
    /// </summary>
    public static bool HasProtected(IReadOnlyList<string> segments, bool windows) => ProtectedEntry(segments, windows) is not null;

    /// <summary>
    /// The protected entry <paramref name="segments"/> fall under, in its canonical spelling (<c>.vscode</c>,
    /// <c>.github/workflows</c>), or null. Same matching as <see cref="HasProtected"/>: any case, 8.3 aliases on
    /// Windows, and a path ending at <c>.github</c> covers <c>.github/workflows</c> (M1-16, M1-20).
    /// </summary>
    public static string? ProtectedEntry(IReadOnlyList<string> segments, bool windows)
    {
        ArgumentNullException.ThrowIfNull(segments);
        foreach (var s in segments)
        {
            if (ProtectedFolders.FirstOrDefault(n => n.Equals(s, StringComparison.OrdinalIgnoreCase) || (windows && IsShortAliasOf(s, n))) is { } name)
            {
                return name;
            }
        }
        foreach (var entry in ProtectedPaths)
        {
            for (var i = 0; i < segments.Count; i++)
            {
                var matched = 0;
                while (matched < entry.Count && i + matched < segments.Count && NameMatches(segments[i + matched], entry[matched], windows))
                {
                    matched++;
                }
                if (matched == entry.Count || (matched > 0 && i + matched == segments.Count))
                {
                    return string.Join('/', entry);
                }
            }
        }
        return null;
    }

    private static bool NameMatches(string segment, string name, bool windows) =>
        segment.Equals(name, StringComparison.OrdinalIgnoreCase) || (windows && IsShortAliasOf(segment, name));

    /// <summary>8.3 alias test: <c>STEM~N[.EXT]</c> where STEM is a prefix (2..6 chars) of the name's letters, or the hashed form.</summary>
    private static bool IsShortAliasOf(string segment, string name)
    {
        var tilde = segment.IndexOf('~', StringComparison.Ordinal);
        if (tilde is < 1 or > 6)
        {
            return false;
        }
        var tail = segment[(tilde + 1)..];
        var dot = tail.IndexOf('.', StringComparison.Ordinal);
        var digits = dot < 0 ? tail : tail[..dot];
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit) || (dot >= 0 && tail.Length - dot - 1 > 3))
        {
            return false;
        }
        var stem = segment[..tilde].ToUpperInvariant();
        var letters = new string(name.Where(char.IsAsciiLetterOrDigit).Take(6).ToArray()).ToUpperInvariant();
        if (letters.Length < 2)
        {
            return false;
        }
        if (stem.Length >= 2 && letters.StartsWith(stem, StringComparison.Ordinal))
        {
            return true;
        }
        return stem.Length == 6 && stem.StartsWith(letters[..2], StringComparison.Ordinal) && stem[2..].All(char.IsAsciiHexDigit);
    }

    private static PathFact Absolute(string value, CommandLocation where)
    {
        if (where.Root is null)
        {
            return PathFact.Unresolved;
        }
        var root = Lexical(where.Root, where.Windows);
        var path = Lexical(value, where.Windows);
        if (root is null || path is null)
        {
            return PathFact.Unresolved;
        }
        var cmp = where.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var common = 0;
        while (common < root.Count && common < path.Count && cmp.Equals(root[common], path[common]))
        {
            common++;
        }
        if (common == path.Count)
        {
            // The root itself or one of its ancestors.
            return PathFact.CoversRoot;
        }
        if (common < root.Count)
        {
            return PathFact.Unresolved;
        }
        return HasProtected(path.Skip(common).ToList(), where.Windows) ? PathFact.Protected : PathFact.None;
    }

    private static bool IsAbsolute(string value) =>
        value.StartsWith('/') || value.StartsWith('\\') || (value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':');

    /// <summary>Segments of an absolute path with <c>.</c> and <c>..</c> applied; null when it climbs above its start.</summary>
    private static List<string>? Lexical(string path, bool windows)
    {
        var result = new List<string>();
        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            result.Add(windows ? path[..2].ToUpperInvariant() : path[..2]);
            path = path[2..];
        }
        foreach (var s in Segments(path))
        {
            if (s == "..")
            {
                if (result.Count == 0 || (result.Count == 1 && result[0].EndsWith(':')))
                {
                    return null;
                }
                result.RemoveAt(result.Count - 1);
                continue;
            }
            result.Add(s);
        }
        return result;
    }

    private static IEnumerable<string> Segments(string path) =>
        path.Split('/', '\\').Where(s => s.Length > 0 && s != ".");
}
