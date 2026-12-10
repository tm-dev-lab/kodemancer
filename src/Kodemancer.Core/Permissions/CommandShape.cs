namespace Kodemancer.Core.Permissions;

/// <summary>
/// Pure helpers over a token list: program canonicalization (LTP-056, LTP-068, LTP-071 Windows
/// notes) and expansion of the commands hidden behind wrappers and shell code (LTP-058, LTP-068).
/// </summary>
public static partial class CommandShape
{
    /// <summary>LTP-058: inner shell code is inspected up to this depth; deeper is opaque.</summary>
    public const int MaxDepth = 4;

    private static readonly string[] ProgramExtensions = [".exe", ".com", ".bat", ".cmd", ".ps1"];

    // LTP-068 Windows note: PowerShell aliases and cmd built-ins that delete collapse to one form.
    private static readonly HashSet<string> RemoveAliases = new(StringComparer.Ordinal)
    {
        "rm", "del", "erase", "rd", "rmdir", "ri", "remove-item",
    };

    private static readonly HashSet<string> Shells = new(StringComparer.Ordinal)
    {
        "sh", "bash", "zsh", "dash", "ksh", "fish", "csh", "tcsh",
    };

    /// <summary>The last path segment, without a leading <c>\</c> (LTP-058 "behind a leading \").</summary>
    public static string Basename(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var t = token.TrimStart('\\');
        var cut = Math.Max(t.LastIndexOf('/'), t.LastIndexOf('\\'));
        return cut >= 0 ? t[(cut + 1)..] : t;
    }

    /// <summary>
    /// Program form used for allow matching (LTP-071): the raw token, never its basename, so a
    /// path-qualified program (<c>/ws/bin/git</c>) does not inherit a bare-name pattern
    /// (<c>git status</c>). On Windows the token is also lowercase, uses <c>\</c> and has no PATHEXT
    /// extension (<c>GIT.EXE</c> is <c>git</c>). Deny and whitelist checks keep basename folding
    /// (<see cref="ProgramKey"/>), which is the fail-closed direction there.
    /// </summary>
    public static string ProgramForAllow(string token, bool windows)
    {
        ArgumentNullException.ThrowIfNull(token);
        return windows ? StripExtension(token.Replace('/', '\\')).ToLowerInvariant() : token;
    }

    /// <summary>
    /// Program name used for deny, wrapper and whitelist checks: basename, no extension, lowercase,
    /// with delete aliases folded to <c>remove-item</c>. Fail-closed on every OS (LTP-068).
    /// </summary>
    public static string ProgramKey(string token)
    {
        var name = StripExtension(Basename(token)).ToLowerInvariant();
        return RemoveAliases.Contains(name) ? "remove-item" : name;
    }

    /// <summary>A plain program name for the closed lists (no alias folding).</summary>
    public static string PlainName(string token) => StripExtension(Basename(token)).ToLowerInvariant();

    public static bool IsAssignment(string token)
    {
        var eq = token.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0)
        {
            return false;
        }
        for (var i = 0; i < eq; i++)
        {
            var c = token[i];
            if (!(c == '_' || char.IsAsciiLetter(c) || (i > 0 && char.IsAsciiDigit(c))))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// M2-06 review F-01: the switch that makes this one command (not its wrapper suffixes) run code given on its own
    /// command line, or null. Stricter than the inspection in <see cref="Expand"/>, for callers that refuse rather than
    /// look inside: cmd <c>/c</c>, <c>/k</c>, <c>/r</c> in any case, attached (<c>/cdir</c>) or chained (<c>/s/c</c>);
    /// a shell's short option cluster holding <c>c</c> (<c>-c</c>, <c>-lc</c>, <c>-ec</c>; fish <c>-C</c> and
    /// <c>--command</c> too) before its first operand, skipping the value of an <c>o</c>/<c>O</c> cluster
    /// (<c>-euo pipefail -c</c>), so <c>bash scripts/test.sh -c Release</c> passes; and every PowerShell parameter that runs code or a script
    /// (<see cref="PowerShellCodeParameter"/>); M2-22: <c>wsl</c> without <c>-e</c>/<c>--exec</c> (<see cref="WslShellCode"/>).
    /// </summary>
    public static string? InlineCodeSwitch(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0)
        {
            return null;
        }
        var name = PlainName(tokens[0]);
        if (name == "cmd")
        {
            return tokens.Skip(1).FirstOrDefault(t => t.StartsWith('/')
                && t.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => char.ToLowerInvariant(s[0]) is 'c' or 'k' or 'r'));
        }
        if (name is "powershell" or "pwsh")
        {
            return tokens.Skip(1).FirstOrDefault(PowerShellCodeParameter);
        }
        if (name == "wsl")
        {
            return WslShellCode(tokens) is { } at ? tokens[at] : null;
        }
        if (!Shells.Contains(name))
        {
            return null;
        }
        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t == "--" || t.Length < 2 || t[0] is not ('-' or '+'))
            {
                return null; // The first operand (a script) ends the shell's options.
            }
            if (t.StartsWith("--", StringComparison.Ordinal))
            {
                if (t[2..].StartsWith('c') || t.StartsWith("--init-command", StringComparison.Ordinal))
                {
                    return t; // fish `--command`, `--init-command`.
                }
                if (t is "--rcfile" or "--init-file")
                {
                    i++;
                }
                continue;
            }
            if (t[0] == '-' && (t.Contains('c', StringComparison.Ordinal) || (name == "fish" && t.Contains('C', StringComparison.Ordinal))))
            {
                return t;
            }
            if (t.Contains('o', StringComparison.Ordinal) || t.Contains('O', StringComparison.Ordinal))
            {
                i++; // `-o pipefail`, `-euo pipefail`: the cluster's option takes the next token as its value.
            }
        }
        return null;
    }

    /// <summary>
    /// A PowerShell parameter that runs code or a script: <c>-Command</c>, <c>-CommandWithArgs</c>/<c>-cwa</c>,
    /// <c>-EncodedCommand</c>/<c>-e</c>/<c>-ec</c> and <c>-File</c>, by any prefix PowerShell accepts, led by
    /// <c>-</c>, <c>--</c>, <c>/</c> or a Unicode dash, with an attached <c>:value</c>.
    /// </summary>
    public static bool PowerShellCodeParameter(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var t = token.ToLowerInvariant();
        var lead = 0;
        while (lead < t.Length && lead < 2 && t[lead] is '-' or '/' or '\u2013' or '\u2014' or '\u2015')
        {
            lead++;
        }
        if (lead == 0)
        {
            return false;
        }
        var colon = t.IndexOf(':', lead);
        var flag = colon > 0 ? t[lead..colon] : t[lead..];
        return flag.Length > 0 && (flag is "cwa" or "e" or "ec"
            || "commandwithargs".StartsWith(flag, StringComparison.Ordinal)
            || "encodedcommand".StartsWith(flag, StringComparison.Ordinal)
            || "file".StartsWith(flag, StringComparison.Ordinal));
    }

    /// <summary>
    /// M2-22: git runs an alias whose value starts with <c>!</c> through the shell, so <c>git -c "alias.p=!a; b" p</c> is
    /// inline shell code. The reason, or null, for any <c>-c alias.*=!...</c> (separate or attached), any
    /// <c>--config-env</c> on an <c>alias.*</c> key (its value comes from a variable the text does not show) and any
    /// leading <c>GIT_CONFIG*</c> assignment (LTP-056 Windows note: configuration, aliases included, set from the
    /// environment). Every token is scanned, not only the global options: a false match only costs a prompt.
    /// </summary>
    public static string? GitShellAlias(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var start = 0;
        for (; start < tokens.Count && IsAssignment(tokens[start]); start++)
        {
            if (tokens[start].StartsWith("GIT_CONFIG", StringComparison.OrdinalIgnoreCase))
            {
                return $"`{tokens[start][..tokens[start].IndexOf('=', StringComparison.Ordinal)]}` sets git configuration, which can define aliases that run shell code (LTP-056)";
            }
        }
        if (start >= tokens.Count || PlainName(tokens[start]) != "git")
        {
            return null;
        }
        for (var i = start + 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var next = i + 1 < tokens.Count ? tokens[i + 1] : string.Empty;
            var setting = t == "-c" ? next : t.StartsWith("-c", StringComparison.Ordinal) ? t[2..] : null;
            var eq = setting?.IndexOf('=', StringComparison.Ordinal) ?? -1;
            var shellAlias = setting is not null && eq > 0 && IsAliasKey(setting) && setting[(eq + 1)..].TrimStart().StartsWith('!');
            var envAlias = t == "--config-env" ? IsAliasKey(next)
                : t.StartsWith("--config-env=", StringComparison.Ordinal) && IsAliasKey(t["--config-env=".Length..]);
            if (shellAlias || envAlias)
            {
                return $"git option `{t}` defines an alias that runs shell code (LTP-056)";
            }
        }
        return null;
    }

    private static bool IsAliasKey(string setting) => setting.TrimStart().StartsWith("alias.", StringComparison.OrdinalIgnoreCase);

    private static string StripExtension(string name)
    {
        foreach (var ext in ProgramExtensions)
        {
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^ext.Length];
            }
        }
        return name;
    }
}
