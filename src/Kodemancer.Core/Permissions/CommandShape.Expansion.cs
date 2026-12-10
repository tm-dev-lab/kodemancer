using System.Text;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Permissions;

/// <summary>The wrapper and inline-code expansion of <see cref="CommandShape"/> (LTP-058, LTP-068) and its caps (M2-22).</summary>
public static partial class CommandShape
{
    /// <summary>
    /// M2-22: wrappers or interpreters behind the first program of one command (<c>timeout 5 env nice sh</c> is 3).
    /// Real commands use 2 or 3; past this the command is refused, never approved.
    /// </summary>
    public const int MaxWrapperChain = 8;

    /// <summary>
    /// M2-22: commands walked in one expansion (the command, each wrapper-headed suffix, each inline-code segment).
    /// Real commands stay under 20; past this the command is refused, never approved (<c>env</c> x150 used to hang).
    /// </summary>
    public const int MaxExpansions = 256;

    /// <summary>
    /// M2-22: tokens across all listed commands. Each suffix is a list that every caller scans (LTP-068 matching), so
    /// this bounds their work: about 350 arguments behind one wrapper (<c>npx eslint</c> plus files) fit.
    /// </summary>
    public const int MaxExpandedTokens = 64 * 1024;

    /// <summary>The stable code of an over-cap command (<see cref="Expand(IReadOnlyList{string}, out bool, out bool)"/>).</summary>
    public const string TooComplexCode = "command_too_complex";

    public static string TooComplexReason { get; } =
        $"{TooComplexCode}: the command chains more than {MaxWrapperChain} wrappers, expands to more than {MaxExpansions} "
        + $"commands or {MaxExpandedTokens} tokens, or is longer than {CommandEvaluator.MaxCommandBytes} bytes, so it cannot "
        + "be checked and is refused";

    /// <summary>As the three-output form; an over-cap command is reported as <paramref name="opaque"/> (fail closed).</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Expand(IReadOnlyList<string> tokens, out bool opaque)
    {
        var all = Expand(tokens, out opaque, out var overCap);
        opaque |= overCap;
        return all;
    }

    /// <summary>
    /// The command itself plus every command it may run: after <c>VAR=x</c>, behind pass-through
    /// wrappers (each token suffix), and inside <c>sh -c</c>, <c>cmd /c</c>, <c>powershell
    /// -Command</c> and <c>wsl</c> code, split on <c>; &amp; |</c> and newlines, up to <see cref="MaxDepth"/>.
    /// <paramref name="opaque"/> is set when some code could not be inspected. M2-22: <paramref name="overCap"/> is set,
    /// and the walk stops, past <see cref="MaxWrapperChain"/>, <see cref="MaxExpansions"/>, <see cref="MaxExpandedTokens"/> or
    /// <see cref="CommandEvaluator.MaxCommandBytes"/>; the list is then partial and the caller must refuse.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Expand(IReadOnlyList<string> tokens, out bool opaque, out bool overCap)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var walk = new Expansion();
        if (tokens.Sum(t => Encoding.UTF8.GetByteCount(t) + 1) > CommandEvaluator.MaxCommandBytes + 1)
        {
            walk.OverCap = true;
        }
        else
        {
            walk.Walk(tokens, 0, suffixesCovered: false);
        }
        opaque = walk.Opaque;
        overCap = walk.OverCap;
        return walk.All;
    }

    /// <summary>
    /// M2-22: <c>wsl</c> hands its arguments to the Linux default shell unless <c>-e</c>/<c>--exec</c> comes first, so
    /// they are shell code. The index of the first token of that code, or null (no command, or <c>--exec</c>). Options
    /// compare case-sensitively, as wsl does: an unknown spelling is never taken for <c>--exec</c>.
    /// </summary>
    public static int? WslShellCode(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t is "-e" or "--exec")
            {
                return null;
            }
            if (t == "--")
            {
                return i + 1 < tokens.Count ? i + 1 : null;
            }
            if (t is "-d" or "--distribution" or "--distribution-id" or "-u" or "--user" or "--cd" or "--shell-type")
            {
                i++;
                continue;
            }
            if (!t.StartsWith('-'))
            {
                return i;
            }
        }
        return null;
    }

    private static string? InlineCode(string name, IReadOnlyList<string> tokens)
    {
        if (name == "wsl")
        {
            return WslShellCode(tokens) is { } at ? string.Join(' ', tokens.Skip(at)) : null;
        }
        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var lower = t.ToLowerInvariant();
            if (Shells.Contains(name) && t.Length > 1 && t[0] == '-' && t[1] != '-' && t.Contains('c', StringComparison.Ordinal))
            {
                return i + 1 < tokens.Count ? tokens[i + 1] : string.Empty;
            }
            if (name == "cmd" && (lower is "/c" or "/k" or "/r"))
            {
                return string.Join(' ', tokens.Skip(i + 1));
            }
            if (name is "powershell" or "pwsh" && lower.Length > 1 && lower[0] == '-' && "-commandwithargs".StartsWith(lower, StringComparison.Ordinal))
            {
                return string.Join(' ', tokens.Skip(i + 1));
            }
        }
        return null;
    }

    private static bool IsRunner(string name) => CommandLists.IsWrapperOrInterpreter(name) || CommandLists.IsPrivilegeProgram(name);

    private sealed class Expansion
    {
        private int _walks;
        private long _tokens;

        public List<IReadOnlyList<string>> All { get; } = [];

        public bool Opaque { get; set; }

        public bool OverCap { get; set; }

        /// <param name="suffixesCovered">
        /// M2-22: this list is a wrapper-headed suffix whose own suffixes the caller's loop already walks, so only its
        /// assignments and inline code are new. Walking them again was what made <c>env</c> x n exponential.
        /// </param>
        public void Walk(IReadOnlyList<string> tokens, int depth, bool suffixesCovered)
        {
            if (OverCap || tokens.Count == 0)
            {
                return;
            }
            if (depth > MaxDepth)
            {
                Opaque = true;
                return;
            }
            if (++_walks > MaxExpansions || !Take(tokens.Count))
            {
                OverCap = true;
                return;
            }
            All.Add(tokens);
            var start = 0;
            while (start < tokens.Count && IsAssignment(tokens[start]))
            {
                start++;
            }
            if (start > 0)
            {
                Walk(tokens.Skip(start).ToList(), depth + 1, suffixesCovered);
                return;
            }
            var name = PlainName(tokens[0]);
            if (InlineCode(name, tokens) is { } code)
            {
                foreach (var segment in SplitSegments(code))
                {
                    Walk(segment, depth + 1, suffixesCovered: false);
                }
            }
            if (suffixesCovered || !IsRunner(name))
            {
                return;
            }
            // LTP-068: every token suffix from the 2nd token on; a suffix headed by another wrapper is expanded in turn.
            var chain = 0;
            for (var i = 1; i < tokens.Count && !OverCap; i++)
            {
                if (!IsRunner(PlainName(tokens[i])))
                {
                    if (Take(tokens.Count - i))
                    {
                        All.Add(tokens.Skip(i).ToList());
                    }
                    continue;
                }
                if (++chain > MaxWrapperChain)
                {
                    OverCap = true;
                    return;
                }
                Walk(tokens.Skip(i).ToList(), depth + 1, suffixesCovered: true);
            }
        }

        /// <summary>Counts <paramref name="count"/> more listed tokens against <see cref="MaxExpandedTokens"/>; false (and over the cap) past it.</summary>
        private bool Take(int count)
        {
            _tokens += count;
            OverCap |= _tokens > MaxExpandedTokens;
            return !OverCap;
        }

        private List<IReadOnlyList<string>> SplitSegments(string code)
        {
            var segments = new List<IReadOnlyList<string>>();
            var current = new StringBuilder();
            char? quote = null;
            foreach (var c in code)
            {
                if (quote is { } q)
                {
                    if (c == q)
                    {
                        quote = null;
                    }
                    current.Append(c);
                    continue;
                }
                if (c is '"' or '\'')
                {
                    quote = c;
                    current.Append(c);
                    continue;
                }
                if (c is ';' or '&' or '|' or '\n' or '\r')
                {
                    Flush(current, segments);
                    continue;
                }
                current.Append(c);
            }
            if (quote is not null)
            {
                Opaque = true;
            }
            Flush(current, segments);
            return segments;
        }

        private void Flush(StringBuilder current, List<IReadOnlyList<string>> segments)
        {
            var text = current.ToString().Trim().TrimStart('(', '{', '\\', '@', '!').Trim();
            current.Clear();
            if (text.Length == 0)
            {
                return;
            }
            var tokens = CommandTokenizer.Tokenize(text);
            if (tokens.TryGetValue(out var list))
            {
                segments.Add(list);
            }
            else
            {
                Opaque = true;
            }
        }
    }
}
