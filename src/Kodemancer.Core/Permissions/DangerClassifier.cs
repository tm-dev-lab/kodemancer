namespace Kodemancer.Core.Permissions;

/// <summary>
/// The dangerous-command classifier used by Full auto. Exclusions (LTP-080, LTP-081, LTP-082
/// protected folders) always go to the human; doubts (LTP-083) go to the judge seam, and to the
/// human while there is no judge. Pure, text-level; path containment is already enforced by the
/// argument rules (LTP-054, links followed), so the disk facts of LTP-082 reduce to protected
/// folders and root cover, placed against the working directory and the root (<see cref="PathFacts"/>).
/// </summary>
public static partial class DangerClassifier
{
    private static readonly HashSet<string> PrivilegeWords = new(StringComparer.Ordinal) { "sudo", "doas", "su", "pkexec", "run0", "runas", "gsudo" };

    private static readonly HashSet<string> GlobalOptions = new(StringComparer.Ordinal)
    {
        "--user", "--global", "--prefix", "--root", "--location", "--userconfig", "--globalconfig", "--install-root", "--config",
    };

    private static readonly HashSet<string> InstallVerbs = new(StringComparer.Ordinal) { "install", "i", "add", "update", "remove", "uninstall", "link", "tool" };

    private static readonly HashSet<string> PackageClis = new(StringComparer.Ordinal)
    {
        "npm", "pnpm", "yarn", "npx", "cargo", "gem", "twine", "mvn", "gradle", "gradlew", "dotnet", "poetry", "mix", "bundle",
        "uv", "pip", "pip3", "flit", "composer", "nuget",
    };

    private static readonly HashSet<string> PublishWords = new(StringComparer.Ordinal)
    {
        "publish", "deploy", "login", "logout", "adduser", "unpublish", "yank", "owner", "token",
    };

    private static readonly HashSet<string> HostChangers = new(StringComparer.Ordinal)
    {
        "setx", "netsh", "set-executionpolicy", "icacls", "takeown", "sc", "new-service", "set-itemproperty", "new-itemproperty",
    };

    /// <summary>The package and build tools whose subcommand decides what runs (publishing, installing, running code).</summary>
    public static IReadOnlySet<string> PackageCliNames => PackageClis;

    /// <summary>Protected folders: repository metadata and the app's own settings (LTP-082, LTP-041).</summary>
    public static IReadOnlySet<string> ProtectedFolders => PathFacts.ProtectedFolders;

    /// <param name="tokens">The command tokens (LTP-053).</param>
    /// <param name="isShellWrapper">The prepared command runs through cmd.exe or PowerShell.</param>
    /// <param name="where">Root and working directory; unknown means every absolute path is a doubt.</param>
    public static DangerAssessment Classify(IReadOnlyList<string> tokens, bool isShellWrapper, CommandLocation? where = null)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        where ??= CommandLocation.Unknown;
        if (tokens.Count == 0 || tokens.Any(t => t.Any(char.IsControl)))
        {
            return Excluded("empty command or control characters (LTP-081)");
        }
        var expanded = CommandShape.Expand(tokens, out var opaque, out var overCap);
        if (overCap)
        {
            return Excluded(CommandShape.TooComplexReason);
        }
        foreach (var cmd in expanded)
        {
            if (Exclusion(cmd) is { } reason)
            {
                return Excluded(reason);
            }
        }
        if (PathFacts.IsProtectedWorkingDirectory(where))
        {
            return Excluded("the working directory is inside .git or .kodemancer (LTP-082)");
        }
        var facts = tokens.Select((t, i) => PathFacts.Candidates(t).Select(c => PathFacts.Of(c, where, argument: i > 0)).ToList()).ToList();
        if (facts.Any(f => f.Contains(PathFact.Protected)))
        {
            return Excluded("a path inside .git or .kodemancer (LTP-082)");
        }
        if (opaque || isShellWrapper || expanded.Any(CommandLists.IsWrapperCommand))
        {
            // M3-24 F-07: a target computed at run time ($HOME, ~, a bare `cd`) is never contained: nothing confines writes at run time.
            return new(DangerKind.Doubt, "a shell, wrapper or interpreter runs code that cannot be judged from text (LTP-083)")
            {
                OpaqueOnly = Contained(expanded, facts, where) && ComputedTarget(expanded, opaque, where) is null,
            };
        }
        if (LaunchedComputedTarget(tokens, where) is { } launched)
        {
            // M3-24 F-07: never opaque-only; in Full auto without Autonomous this goes to the judge or the human.
            return new(DangerKind.Doubt, $"a shell or interpreter started by another program has a target computed at run time: {launched} (LTP-083)");
        }
        // A plain program gets `$HOME` as literal text (no shell expands it); a .cmd/.bat target is a shell wrapper (above), and
        // its arguments were already refused on `%` and `!` (LTP-053 BatBadBut).
        if (tokens.Any(HasDynamicText))
        {
            return new(DangerKind.Doubt, "a variable or substitution construct (LTP-083)") { OpaqueOnly = Contained(expanded, facts, where) };
        }
        if (facts.Any(f => f.Contains(PathFact.CoversRoot)))
        {
            return new(DangerKind.Doubt, "a path that covers the workspace root (LTP-082)");
        }
        if (facts.Any(f => f.Contains(PathFact.Unresolved)))
        {
            return new(DangerKind.Doubt, "an absolute path that cannot be placed inside the workspace (LTP-082)");
        }
        return DangerAssessment.Safe;
    }

    /// <summary>LTP-081 principle exclusions for one subcommand.</summary>
    public static string? Exclusion(IReadOnlyList<string> cmd)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var name = CommandShape.PlainName(cmd[0]);
        var args = cmd.Skip(1).ToList();
        var lower = args.Select(a => a.ToLowerInvariant()).ToList();
        var sub = lower.FirstOrDefault(a => !a.StartsWith('-')) ?? string.Empty;
        if (CommandShape.GitShellAlias(cmd) is { } alias)
        {
            return alias; // M2-22: never cleared by the judge.
        }
        if (cmd.Any(t => PrivilegeWords.Contains(CommandShape.PlainName(t))))
        {
            return "privilege program named in the command (LTP-081)";
        }
        if (name == "git")
        {
            if (sub is "push" or "remote" or "config" or "clean" || sub.StartsWith("filter-", StringComparison.Ordinal)
                || lower.Any(a => a == "-c" || a.StartsWith("--git-dir", StringComparison.Ordinal) || a.StartsWith("--work-tree", StringComparison.Ordinal))
                || (sub == "reset" && lower.Contains("--hard")))
            {
                return "remote or destructive git operation (LTP-081)";
            }
            return null;
        }
        if (lower.Any(a => GlobalOptions.Contains(a.Split('=')[0])) || (lower.Contains("-g") && lower.Any(InstallVerbs.Contains)))
        {
            return "global or user-level install or configuration (LTP-081)";
        }
        if (name is "cargo" && (lower.Contains("-z") || args.Contains("-Z")))
        {
            return "cargo unstable flags (LTP-081)";
        }
        if (PackageClis.Contains(name) && lower.Any(a => PublishWords.Contains(a) || a.EndsWith(".publish", StringComparison.Ordinal) || a.Contains(":publish", StringComparison.Ordinal)))
        {
            return "publishing, authentication or registry ownership (LTP-081)";
        }
        if ((name is "cargo" or "go" && sub == "install")
            || (name is "npm" or "pnpm" or "yarn" or "pip" or "pip3" && sub is "config" or "set" or "global" or "link")
            || (name == "dotnet" && sub == "nuget" && lower.Contains("push"))
            || (name == "go" && sub == "env" && (lower.Contains("-w") || lower.Contains("-u"))))
        {
            return "global install or configuration change (LTP-081)";
        }
        // Windows note (LTP-081).
        if ((name is "winget" or "choco" or "scoop" && sub is "install" or "upgrade" or "update")
            || (name == "reg" && sub is "add" or "delete" or "import" or "copy" or "restore" or "load")
            || (name == "install-module" && lower.Contains("allusers"))
            || HostChangers.Contains(name))
        {
            return "host-level install or configuration (LTP-081)";
        }
        return null;
    }

    private static DangerAssessment Excluded(string reason) => new(DangerKind.Excluded, reason);

    /// <summary>
    /// M3-24 F-04: a doubt is only opaque when no LTP-082 fact is known against it, in its own tokens or in the commands a
    /// wrapper's text expands to (<c>sh -c 'cat /etc/passwd'</c>): no path on the root, none that cannot be placed inside it,
    /// none under a protected folder. F-07 adds <see cref="ComputedTarget"/> for wrapped code. Interpreter code the gate cannot read
    /// is the accepted residual risk of Full auto: the Job Object limits processes, memory and time, not where files are written,
    /// and the folder boundary is a static check of the command text (BLUEPRINT §4.1 (10)).
    /// </summary>
    private static bool Contained(IReadOnlyList<IReadOnlyList<string>> expanded, List<List<PathFact>> facts, CommandLocation where)
    {
        if (facts.Any(f => f.Any(fact => fact != PathFact.None)))
        {
            return false;
        }
        // Linear over the expansion (F-07 follow-up, CommandHardeningTests DoS bound): a wrapper's token suffix holds its
        // parent's token objects, and a token read as an argument there already got every fact it can get at index 0.
        var roots = new List<IReadOnlyList<string>>();
        foreach (var cmd in expanded)
        {
            if (roots.Any(root => IsSuffixOf(cmd, root)))
            {
                continue;
            }
            roots.Add(cmd);
            for (var i = 0; i < cmd.Count; i++)
            {
                foreach (var candidate in PathFacts.Candidates(cmd[i]))
                {
                    if (PathFacts.Of(candidate, where, argument: i > 0) != PathFact.None)
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    private static bool HasDynamicText(string token) =>
        token.Contains('$', StringComparison.Ordinal) || token.Contains('`', StringComparison.Ordinal)
        || Tools.Commands.ArgumentRules.HasWindowsVariable(token);
}
