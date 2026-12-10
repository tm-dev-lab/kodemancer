using System.Text.RegularExpressions;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// M3-24 review F-07: what keeps a shell, wrapper or interpreter doubt from running unattended in Autonomous mode even
/// with no LTP-082 fact against it. A path the gate cannot read from the text (a variable, a substitution, <c>~</c>, a
/// folder change to anywhere but a literal folder inside the project) is not contained: nothing confines where files are
/// written at run time (the Job Object limits processes, memory and time; the folder boundary is a static check of the
/// command text).
/// </summary>
public static partial class DangerClassifier
{
    private static readonly HashSet<string> FolderChangers = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "chdir", "pushd", "set-location", "sl", "push-location",
    };

    private static readonly HashSet<string> FolderReturns = new(StringComparer.OrdinalIgnoreCase) { "popd", "pop-location" };

    /// <summary>Flags that put inline code in the next token of an interpreter (<c>python -c</c>, <c>node -e</c>, <c>php -r</c>).</summary>
    private static readonly HashSet<string> InlineCodeFlags = new(StringComparer.Ordinal) { "-c", "-e", "-E", "--eval", "-p", "--print", "-r" };

    private static readonly string[] HomeWords =
    [
        "expanduser", "homedir", "userprofile", "getenv", "environ", "process.env", ".home", "appdata", "tmpdir", "gettempdir",
    ];

    /// <summary>
    /// The first reason <paramref name="expanded"/> (the command and every command it may run) has a target computed at run
    /// time, or null. Unreadable wrapped code (<paramref name="opaque"/>) counts: what cannot be read cannot be placed.
    /// </summary>
    internal static string? ComputedTarget(IReadOnlyList<IReadOnlyList<string>> expanded, bool opaque, CommandLocation where)
    {
        if (opaque)
        {
            return "wrapped code that cannot be read";
        }
        // Linear over the expansion (CommandHardeningTests DoS bound): a wrapper's token suffixes hold the same token objects
        // as the list they come from, and every check below reads a suffix's words as a run of its parent's words, so only
        // lists that are not a suffix of one already scanned are read.
        var scanned = new List<IReadOnlyList<string>>();
        foreach (var cmd in expanded)
        {
            if (scanned.Any(root => IsSuffixOf(cmd, root)))
            {
                continue;
            }
            scanned.Add(cmd);
            if (ScanRoot(cmd, where) is { } reason)
            {
                return reason;
            }
        }
        return null;
    }

    private static string? ScanRoot(IReadOnlyList<string> cmd, CommandLocation where)
    {
        foreach (var t in cmd)
        {
            if (t.AsSpan().IndexOfAny(DynamicChars) >= 0 && (HasDynamicText(t) || DelayedVariable().IsMatch(t)))
            {
                return $"`{t}` is computed at run time";
            }
        }
        var words = Words(string.Join(' ', cmd));
        if (words.FirstOrDefault(w => w is not null && w.StartsWith('~')) is { } home)
        {
            return $"`{home}` names the home folder";
        }
        if (FolderChange(words, where) is { } change)
        {
            return change;
        }
        // Inline code may follow any interpreter in the list (`env python -c ...`), not only the first token.
        for (var i = 0; i < cmd.Count; i++)
        {
            if (CommandLists.IsInterpreter(CommandShape.PlainName(cmd[i])) && InlineInterpreterCode(cmd, i) is { } code)
            {
                return code;
            }
        }
        return null;
    }

    /// <summary><paramref name="list"/> is a tail of <paramref name="root"/> holding the very same token objects.</summary>
    private static bool IsSuffixOf(IReadOnlyList<string> list, IReadOnlyList<string> root)
    {
        var offset = root.Count - list.Count;
        if (offset < 0)
        {
            return false;
        }
        for (var i = 0; i < list.Count; i++)
        {
            if (!ReferenceEquals(list[i], root[offset + i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// A shell or interpreter started by a program the expansion does not walk (<c>npm exec -- bash -c '...'</c>,
    /// <c>pnpm exec sh -c '...'</c>): the first token after the program that names one is expanded on its own, and the
    /// reason its code has a computed target, or null.
    /// </summary>
    internal static string? LaunchedComputedTarget(IReadOnlyList<string> tokens, CommandLocation where)
    {
        for (var i = 1; i < tokens.Count; i++)
        {
            if (!CommandLists.IsWrapperOrInterpreter(CommandShape.PlainName(tokens[i])))
            {
                continue;
            }
            // Later wrappers are suffixes of this one, which the expansion walks: the first is enough.
            var inner = CommandShape.Expand(tokens.Skip(i).ToList(), out var opaque, out var overCap);
            return overCap ? CommandShape.TooComplexReason : ComputedTarget(inner, opaque, where);
        }
        return null;
    }

    /// <summary>A folder change whose target is not a literal folder inside the project (<c>cd</c>, <c>cd -</c>, <c>cd ~</c>, <c>popd</c>).</summary>
    private static string? FolderChange(List<string?> words, CommandLocation where)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word is null)
            {
                continue;
            }
            if (GluedFolderChange().IsMatch(word) || FolderReturns.Contains(word))
            {
                return $"`{word}` changes to a folder computed at run time";
            }
            if (!FolderChangers.Contains(word))
            {
                continue;
            }
            var at = i + 1;
            // Options: PowerShell `-Path`/`-LiteralPath`, cmd `/d`; a lone `-` or `+` is a target (the previous folder).
            while (at < words.Count && words[at] is { Length: > 1 } option && (option[0] == '-' || (option.Length == 2 && option[0] == '/')))
            {
                at++;
            }
            var target = at < words.Count ? words[at] : null;
            // Each `..` climbs from the folder the previous change left, which the text does not track: never literal.
            if (target is null or "-" || target.StartsWith('+') || target.Split('/', '\\').Contains("..")
                || PathFacts.Of(target, where) != PathFact.None)
            {
                return $"`{word}` changes to a folder that is not a literal folder inside the project";
            }
        }
        return null;
    }

    /// <summary>Inline interpreter code (<c>python -c</c>, <c>node -e</c>, <c>ruby -e</c>, <c>perl -e</c>, <c>php -r</c>) that names a place outside the text.</summary>
    private static string? InlineInterpreterCode(IReadOnlyList<string> cmd, int start)
    {
        for (var i = start + 1; i + 1 < cmd.Count; i++)
        {
            if (!InlineCodeFlags.Contains(cmd[i]))
            {
                continue;
            }
            var code = cmd[i + 1];
            if (code.IndexOfAny(['~', '$', '%']) >= 0 || code.Contains("..", StringComparison.Ordinal) || AbsolutePathInCode().IsMatch(code)
                || HomeWords.Any(w => code.Contains(w, StringComparison.OrdinalIgnoreCase)))
            {
                return "inline interpreter code names a place the gate cannot read";
            }
        }
        return null;
    }

    /// <summary>The words of a command's text; null marks a separator (<c>; &amp; | ( ) { } =</c>, a newline), so a target never crosses one.</summary>
    private static List<string?> Words(string text)
    {
        var words = new List<string?>();
        foreach (var piece in WordPieces().Matches(text).Select(m => m.Value))
        {
            if (piece.Length == 1 && Separators.Contains(piece[0]))
            {
                words.Add(null);
                continue;
            }
            var word = piece.Trim('"', '\'');
            if (word.Length > 0)
            {
                words.Add(word);
            }
        }
        return words;
    }

    private static readonly System.Buffers.SearchValues<char> DynamicChars = System.Buffers.SearchValues.Create("$`%!");

    private const string Separators = ";&|(){}=\n\r`";

    [GeneratedRegex(@"[;&|(){}=\n\r`]|[^\s;&|(){}=`]+")]
    private static partial Regex WordPieces();

    [GeneratedRegex(@"^(?:cd|chdir)[.\\/~]", RegexOptions.IgnoreCase)]
    private static partial Regex GluedFolderChange();

    /// <summary>cmd delayed expansion (<c>!NAME!</c>).</summary>
    [GeneratedRegex(@"![A-Za-z_][A-Za-z0-9_]*!")]
    private static partial Regex DelayedVariable();

    /// <summary>An absolute path starting a word or a string in code: <c>/x</c>, <c>C:\x</c>, <c>\\srv</c>.</summary>
    [GeneratedRegex(@"(?:^|[\s'""(=,\[])(?:/[A-Za-z0-9._~]|[A-Za-z]:[\\/]|\\\\)")]
    private static partial Regex AbsolutePathInCode();
}
