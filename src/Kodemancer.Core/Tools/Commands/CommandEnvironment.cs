using System.Collections;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-062 (and rulebook chapter 02 open question 1): the child environment is built from an
/// allowlist of host variables plus pinned values, never inherited wholesale, so the harness's own
/// credentials and any API keys never reach an agent-run command. Temp variables point to a
/// per-command folder (the /tmp lesson).
/// </summary>
public static class CommandEnvironment
{
    /// <summary>Host variables passed through when present. Everything else is dropped.</summary>
    public static readonly IReadOnlyList<string> PassThrough =
    [
        // Program lookup and the OS itself.
        "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec", "OS",
        "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "NUMBER_OF_PROCESSORS",
        "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432",
        "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432",
        // User profile: git, dotnet, npm and cargo need a home for caches and config.
        "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "USER", "USERNAME", "LOGNAME",
        // Locale and time.
        "LANG", "LC_ALL", "LC_CTYPE", "TZ",
        // Toolchain locations.
        "DOTNET_ROOT", "JAVA_HOME", "GOROOT", "GOPATH", "CARGO_HOME", "RUSTUP_HOME",
        // Network proxies, so package restores work behind a corporate proxy.
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "no_proxy", "all_proxy",
    ];

    /// <summary>Values always set, overriding the host: no prompts, no pagers, no colors, UTF-8 output (LTP-061 Windows note).</summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_CONFIG_NOSYSTEM"] = "1",
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_PAGER"] = "cat",
        ["PAGER"] = "cat",
        ["TERM"] = "dumb",
        ["NO_COLOR"] = "1",
        ["PYTHONUTF8"] = "1",
        ["PYTHONIOENCODING"] = "utf-8",
        ["DOTNET_CLI_UI_LANGUAGE"] = "en",
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
        ["DOTNET_NOLOGO"] = "1",
    };

    /// <summary>
    /// Builds the child environment. <paramref name="host"/> is usually
    /// <see cref="Environment.GetEnvironmentVariables()"/>; <paramref name="extra"/> holds caller-trusted
    /// additions applied last. Names compare case-insensitively on Windows.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Build(
        IDictionary host, string tempDirectory, bool windows, IReadOnlyDictionary<string, string>? extra = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDirectory);
        var comparer = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var hostValues = new Dictionary<string, string>(comparer);
        foreach (DictionaryEntry e in host)
        {
            if (e.Key is string k && e.Value is string v)
            {
                hostValues[k] = v;
            }
        }
        var env = new Dictionary<string, string>(comparer);
        foreach (var name in PassThrough)
        {
            if (hostValues.TryGetValue(name, out var value) && !env.ContainsKey(name))
            {
                env[name] = value;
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
        return env;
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
}
