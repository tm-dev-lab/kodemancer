namespace Kodemancer.Core.Permissions;

/// <summary>
/// Hard program rules applied before any allowlist or approval (LTP-074 steps 1-2): privilege
/// escalation (LTP-058), the Architect's read-only set (LTP-055), and the git (LTP-056) and search
/// flag (LTP-057) whitelists. Privilege gets guidance (not a denial, LTP-018), role rules deny, and
/// whitelist misses ask the human with the reason (market audit Q7) via <see cref="CheckWhitelist"/>.
/// </summary>
public static class ProgramRules
{
    public const string PrivilegeRefusal = Tools.ElevationGuidance.PrivilegeRefusal;

    private static readonly HashSet<string> GitReadOnly = new(StringComparer.Ordinal)
    {
        "status", "log", "diff", "show", "ls-files", "rev-parse", "branch", "blame", "shortlog", "describe", "cat-file", "rev-list",
    };

    private static readonly HashSet<string> GitDeveloperExtra = new(StringComparer.Ordinal) { "add", "commit", "restore" };

    private static readonly string[] GitDangerousPrefixes =
    [
        "--output", "--ext-diff", "--textconv", "--open-files-in-pager", "-O", "--exec", "--no-index", "--upload-pack", "--receive-pack",
    ];

    private static readonly HashSet<string> ArchitectPrograms = new(StringComparer.Ordinal) { "ls", "cat", "head", "tail", "wc", "git" };

    private static readonly HashSet<string> SearchPrograms = new(StringComparer.Ordinal) { "grep", "rg", "find", "findstr", "select-string" };

    private static readonly HashSet<string> GrepLong = new(StringComparer.Ordinal)
    {
        "--ignore-case", "--line-number", "--count", "--files-with-matches", "--word-regexp", "--invert-match",
        "--extended-regexp", "--fixed-strings", "--no-messages", "--quiet", "--silent",
    };

    private static readonly HashSet<string> RgLong = new(StringComparer.Ordinal)
    {
        "--ignore-case", "--line-number", "--count", "--files-with-matches", "--word-regexp", "--invert-match",
        "--fixed-strings", "--smart-case",
    };

    private static readonly HashSet<string> FindWithValue = new(StringComparer.Ordinal)
    {
        "-name", "-iname", "-type", "-maxdepth", "-mindepth", "-path", "-ipath", "-size", "-newer",
    };

    private static readonly HashSet<string> FindFlags = new(StringComparer.Ordinal) { "-empty", "-print", "-not", "-o", "-a", "-prune" };

    /// <summary>LTP-058: any expanded command whose program is an escalation program.</summary>
    public static string? CheckPrivilege(IReadOnlyList<IReadOnlyList<string>> expanded)
    {
        ArgumentNullException.ThrowIfNull(expanded);
        foreach (var cmd in expanded)
        {
            var name = CommandShape.PlainName(cmd[0]);
            if (CommandLists.IsPrivilegeProgram(name))
            {
                return PrivilegeRefusal;
            }
            // Windows note: Start-Process -Verb RunAs, also attached (`-Verb:RunAs`, `-Ve:RunAs`) and `-RunAs` (Credential alias).
            if (name == "start-process" && cmd.Skip(1).Any(IsRunAs))
            {
                return PrivilegeRefusal;
            }
        }
        return null;
    }

    private static bool IsRunAs(string token)
    {
        var value = token[(token.LastIndexOf(':') + 1)..].Trim().Trim('\'', '"').TrimStart('-', '/');
        return value.Equals("runas", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Role rules for one expanded command (LTP-039, LTP-055); a non-null result is a denial.</summary>
    public static string? Check(IReadOnlyList<string> cmd, AgentRole role)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var name = CommandShape.PlainName(cmd[0]);
        if (role == AgentRole.Reviewer)
        {
            return "the Reviewer cannot run commands (LTP-039)";
        }
        if (role == AgentRole.Architect)
        {
            if (!ArchitectPrograms.Contains(name))
            {
                return $"`{name}` is not permitted for the Architect; it may run only ls, cat, head, tail, wc and read-only git (LTP-055)";
            }
            // LTP-054: the Architect may name a program by path only for a read-only program in a system directory.
            if (TrustedLocations.IsPathQualified(cmd[0]) && !TrustedLocations.IsTrustedProgram(cmd[0]))
            {
                return $"`{cmd[0]}` is not in a system directory; the Architect may run only system programs (LTP-054, LTP-055)";
            }
            if (cmd.Any(t => t.IndexOfAny([';', '|', '&', '<', '>', '`', '$', '(', ')', '\\', '\n', '\r']) >= 0))
            {
                return "shell operator characters are not permitted for the Architect (LTP-055)";
            }
        }
        return null;
    }

    /// <summary>
    /// LTP-056/LTP-057 whitelists for one expanded command. A non-null result is not a denial: the
    /// command asks the human, once, with this reason (market audit Q7).
    /// </summary>
    public static string? CheckWhitelist(IReadOnlyList<string> cmd, AgentRole role)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var name = CommandShape.PlainName(cmd[0]);
        if (name == "git")
        {
            return CheckGit(cmd, developer: role == AgentRole.Developer);
        }
        return SearchPrograms.Contains(name) ? CheckSearch(name, cmd) : null;
    }

    /// <summary>LTP-056 git whitelist.</summary>
    public static string? CheckGit(IReadOnlyList<string> cmd, bool developer)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var i = 1;
        while (i < cmd.Count && cmd[i] is "--no-pager" or "--no-optional-locks")
        {
            i++;
        }
        if (i >= cmd.Count)
        {
            return "git needs a subcommand";
        }
        var sub = cmd[i];
        if (sub.StartsWith('-'))
        {
            return $"git global option `{sub}` is outside the whitelist; only --no-pager and --no-optional-locks are on it (LTP-056)";
        }
        if (!GitReadOnly.Contains(sub) && !(developer && GitDeveloperExtra.Contains(sub)))
        {
            return $"git {sub} is outside the git whitelist (LTP-056)";
        }
        var rest = cmd.Skip(i + 1).ToList();
        foreach (var t in rest)
        {
            if (t is "-c" or "-C" || GitDangerousPrefixes.Any(p => t.StartsWith(p, StringComparison.Ordinal)))
            {
                return $"git option `{t}` is outside the git whitelist (LTP-056)";
            }
        }
        if (sub == "branch" && rest.Count > 0 && !rest.All(t => t is "--list" or "-l"))
        {
            return "git branch is permitted only with no arguments, --list or -l (LTP-056)";
        }
        return null;
    }

    /// <summary>LTP-057 exact flag whitelists; recursion and link-following are refused.</summary>
    public static string? CheckSearch(string name, IReadOnlyList<string> cmd)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (name is "findstr" or "select-string")
        {
            return $"`{name}` is not permitted; use search_code (LTP-057)";
        }
        if (name == "find")
        {
            for (var i = 1; i < cmd.Count; i++)
            {
                var t = cmd[i];
                if (!t.StartsWith('-'))
                {
                    continue;
                }
                if (FindWithValue.Contains(t))
                {
                    i++;
                    continue;
                }
                if (!FindFlags.Contains(t))
                {
                    return $"find option `{t}` is outside the search whitelist (LTP-057)";
                }
            }
            return null;
        }
        var letters = name == "grep" ? "inclwvExFsq" : "inclwvFS";
        var longs = name == "grep" ? GrepLong : RgLong;
        for (var i = 1; i < cmd.Count; i++)
        {
            var t = cmd[i];
            if (t == "--")
            {
                return null;
            }
            if (!t.StartsWith('-') || t == "-")
            {
                continue;
            }
            var ok = t.StartsWith("--", StringComparison.Ordinal) ? longs.Contains(t) : t.Skip(1).All(c => letters.Contains(c, StringComparison.Ordinal));
            if (!ok)
            {
                return $"{name} option `{t}` is outside the search whitelist (LTP-057)";
            }
        }
        return null;
    }
}
