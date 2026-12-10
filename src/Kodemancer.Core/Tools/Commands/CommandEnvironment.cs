using System.Collections;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// The child environment. M1-16 market decision, overriding LTP-062's "built explicitly instead of
/// inherited" (the allowlist of rulebook chapter 02 open question 1): like Codex's default
/// <c>shell_environment_policy</c> and Claude Code, commands inherit the user's environment, minus every
/// variable whose NAME looks secret (<see cref="LooksSecret"/>), matched generically. No language or
/// toolchain is named anywhere (BLUEPRINT principle 8). Git's config-injection, program and repository
/// variables are dropped (git is the app's own integration tool, LTP-056), callers add the exact names of their own key
/// variables (<c>scrub</c>), generic pins are applied, and temp variables point to a per-command
/// folder (the /tmp lesson).
/// </summary>
public static class CommandEnvironment
{
    /// <summary>Name fragments that mark a secret anywhere in the name (case-insensitive).</summary>
    public static readonly IReadOnlyList<string> SecretFragments = ["KEY", "SECRET", "TOKEN", "PASSWORD", "PASSWD", "CREDENTIAL"];

    /// <summary>Name parts that mark a secret only as a whole word (split on non-alphanumerics): AUTH, not AUTHOR.</summary>
    public static readonly IReadOnlyList<string> SecretWords = ["AUTH"];

    /// <summary>
    /// Git variables dropped by name prefix (LTP-056): those that inject configuration or run programs (the effect of the
    /// banned <c>-c core.pager=…</c> and <c>--ext-diff</c>), and those that bind git to another repository than the
    /// workspace. Exact names, not every <c>GIT_</c> variable (author and committer identity are inherited); the pins below win.
    /// </summary>
    public static readonly IReadOnlyList<string> GitInjectionPrefixes =
    [
        "GIT_CONFIG", "GIT_EXEC_PATH", "GIT_SSH", "GIT_ASKPASS", "GIT_EXTERNAL_DIFF", "GIT_PROXY_COMMAND", "GIT_EDITOR",
        "GIT_SEQUENCE_EDITOR", "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES",
    ];

    /// <summary>
    /// Values always set, overriding the host: no prompts, no pagers, no colors. Git's are kept because git is the
    /// app's own integration tool (LTP-056), not a project toolchain; no language or build tool is pinned (principle 8).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_PAGER"] = "cat",
        ["PAGER"] = "cat",
        ["TERM"] = "dumb",
        ["NO_COLOR"] = "1",
    };

    /// <summary>M1-16: a variable whose name looks like it holds a secret.</summary>
    public static bool LooksSecret(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var upper = name.ToUpperInvariant();
        if (SecretFragments.Any(f => upper.Contains(f, StringComparison.Ordinal)))
        {
            return true;
        }
        var words = new string(upper.Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Any(w => SecretWords.Contains(w));
    }

    /// <summary>
    /// Builds the child environment. <paramref name="host"/> is usually
    /// <see cref="Environment.GetEnvironmentVariables()"/>; <paramref name="extra"/> holds caller-trusted
    /// additions applied last. Names compare case-insensitively on Windows.
    /// </summary>
    /// <param name="scrub">Exact names to drop as well, e.g. the variables holding the app's own provider keys.</param>
    public static IReadOnlyDictionary<string, string> Build(
        IDictionary host, string tempDirectory, bool windows, IReadOnlyDictionary<string, string>? extra = null,
        IEnumerable<string>? scrub = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDirectory);
        var comparer = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var dropped = new HashSet<string>(scrub ?? [], StringComparer.OrdinalIgnoreCase);
        var env = new Dictionary<string, string>(comparer);
        foreach (DictionaryEntry e in host)
        {
            if (e.Key is string k && e.Value is string v && !Dropped(k, dropped))
            {
                env[k] = v;
            }
        }
        foreach (var (k, v) in Pinned)
        {
            env[k] = v;
        }
        env["TMPDIR"] = tempDirectory;
        env["TEMP"] = tempDirectory;
        env["TMP"] = tempDirectory;
        foreach (var (k, v) in extra ?? new Dictionary<string, string>())
        {
            env[k] = v;
        }
        if (env.Keys.FirstOrDefault(k => comparer.Equals(k, "PATH")) is { } pathKey)
        {
            env[pathKey] = SearchablePath(env[pathKey], windows);
        }
        return env;
    }

    /// <summary>
    /// Review F-02 (fail closed, one place): keeps only the PATH entries that name a directory whatever the current
    /// location (<see cref="ProgramResolver.SearchableDirectory"/>). PowerShell searches a relative entry such as
    /// <c>.</c> or <c>node_modules\.bin</c> (and a rooted <c>\bin</c>) against the session's location, so a file the
    /// model wrote there would run in place of the program the gate checked. The gate resolves against this same built
    /// environment, so both search the same directories.
    /// </summary>
    public static string SearchablePath(string path, bool windows)
    {
        ArgumentNullException.ThrowIfNull(path);
        var separator = windows ? ';' : ':';
        // The normalized directories (trimmed, unquoted), exactly what the gate searches, so both read PATH the same way.
        return string.Join(separator, path.Split(separator).Select(e => ProgramResolver.SearchableDirectory(e, windows)).OfType<string>());
    }

    /// <summary>Value of <paramref name="name"/> in a built environment, matching case-insensitively on Windows.</summary>
    public static string? Get(IReadOnlyDictionary<string, string> env, string name, bool windows)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.TryGetValue(name, out var v))
        {
            return v;
        }
        return windows ? env.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;
    }

    private static bool Dropped(string name, HashSet<string> scrub) =>
        scrub.Contains(name) || LooksSecret(name)
        || GitInjectionPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
}
