using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Cli;

/// <summary>Per-OS locations of the config file and the user data folder.</summary>
public static class CliPaths
{
    /// <summary>Windows <c>%APPDATA%\Kodemancer\config.json</c>; else <c>$XDG_CONFIG_HOME/kodemancer/config.json</c> or <c>~/.config/kodemancer/config.json</c>.</summary>
    public static string? DefaultConfigFile(CliHost host) => ConfigDirectory(host) is { } dir ? Path.Combine(dir, "config.json") : null;

    public static string? ConfigDirectory(CliHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.IsWindows)
        {
            return NonEmpty(host.GetEnv("APPDATA")) is { } appData ? Path.Combine(appData, "Kodemancer") : null;
        }
        if (NonEmpty(host.GetEnv("XDG_CONFIG_HOME")) is { } xdg)
        {
            return Path.Combine(xdg, "kodemancer");
        }
        return NonEmpty(host.GetEnv("HOME")) is { } home ? Path.Combine(home, ".config", "kodemancer") : null;
    }

    /// <summary>Windows <c>%LOCALAPPDATA%\Kodemancer\sessions</c>; else <c>$XDG_DATA_HOME/kodemancer/sessions</c> or <c>~/.local/share/kodemancer/sessions</c>.</summary>
    public static string? SessionsDirectory(CliHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.IsWindows)
        {
            return NonEmpty(host.GetEnv("LOCALAPPDATA")) is { } local ? Path.Combine(local, "Kodemancer", "sessions") : null;
        }
        if (NonEmpty(host.GetEnv("XDG_DATA_HOME")) is { } xdg)
        {
            return Path.Combine(xdg, "kodemancer", "sessions");
        }
        return NonEmpty(host.GetEnv("HOME")) is { } home ? Path.Combine(home, ".local", "share", "kodemancer", "sessions") : null;
    }

    /// <summary>True when <paramref name="file"/> lies inside <paramref name="repo"/> (lexically and with links resolved).</summary>
    public static bool IsInside(string file, string repo, bool windows)
    {
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var f in Candidates(file))
        {
            foreach (var r in Candidates(repo))
            {
                var root = Path.TrimEndingDirectorySeparator(r) + Path.DirectorySeparatorChar;
                if (f.StartsWith(root, comparison) || string.Equals(Path.TrimEndingDirectorySeparator(f), Path.TrimEndingDirectorySeparator(r), comparison))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static IEnumerable<string> Candidates(string path)
    {
        var full = Path.GetFullPath(path);
        yield return full;
        if (Real(full) is { } real && real != full)
        {
            yield return real;
        }
    }

    /// <summary>The path with links in its existing ancestors resolved (best effort; null when nothing resolves).</summary>
    private static string? Real(string full)
    {
        try
        {
            var parts = new Stack<string>();
            var current = full;
            while (!string.IsNullOrEmpty(current) && !Path.Exists(current))
            {
                parts.Push(Path.GetFileName(current));
                current = Path.GetDirectoryName(current);
            }
            if (string.IsNullOrEmpty(current))
            {
                return null;
            }
            var resolved = ResolveAll(current);
            return parts.Aggregate(resolved, Path.Combine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ResolveAll(string existing)
    {
        var parent = Path.GetDirectoryName(existing);
        var head = parent is null ? existing : Path.Combine(ResolveAll(parent), Path.GetFileName(existing));
        var info = new FileInfo(head);
        var target = info.LinkTarget is null ? null : info.ResolveLinkTarget(returnFinalTarget: true);
        return target?.FullName ?? head;
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

/// <summary>Resolves <c>env:NAME</c> and <c>credman:NAME</c> key references. Errors name the reference, never a key.</summary>
public sealed class KeyResolver(CliHost host)
{
    public Result<SecretValue, BindingError> Resolve(string keyRef)
    {
        ArgumentNullException.ThrowIfNull(keyRef);
        if (!ModelConfigLoader.ValidKeyRef(keyRef))
        {
            return new BindingError("invalid_key_ref");
        }
        var colon = keyRef.IndexOf(':', StringComparison.Ordinal);
        var scheme = keyRef[..colon];
        var name = keyRef[(colon + 1)..];
        if (scheme == "env")
        {
            var value = host.GetEnv(name);
            return string.IsNullOrWhiteSpace(value) ? new BindingError("key_env_missing", name) : Found(value);
        }
        if (!host.IsWindows || host.ReadCredential is null)
        {
            return new BindingError("credman_unsupported", name);
        }
        var stored = host.ReadCredential(name);
        return string.IsNullOrWhiteSpace(stored) ? new BindingError("credman_missing", name) : Found(stored);
    }

    /// <summary>
    /// M1-16: the variable names behind every <c>env:</c> key reference of every connection. Each entry point that
    /// runs agent commands with resolved keys (<c>run</c>, <c>eval</c>) drops them from the child environment,
    /// whatever their name (the generic secret-name filter cannot see <c>env:OPENROUTER</c>).
    /// </summary>
    public static IReadOnlyList<string> EnvVariables(ModelConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Connections
            .Select(c => c.KeyRef)
            .OfType<string>()
            .Where(r => r.StartsWith("env:", StringComparison.Ordinal))
            .Select(r => r[4..])
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A resolved key is registered for exact-match redaction for the rest of the process (LTP-077).</summary>
    private static SecretValue Found(string raw)
    {
        var key = raw.Trim();
        Kodemancer.Core.Permissions.SecretRedactor.Register(key);
        return new SecretValue(key);
    }

    /// <summary>Plain-language reason for a key error (names only).</summary>
    public static string Describe(BindingError error) => error.Code switch
    {
        "key_env_missing" => $"environment variable {error.Subject} is not set",
        "credman_unsupported" => $"credman:{error.Subject} needs Windows Credential Manager (this is not Windows); use env:NAME",
        "credman_missing" => $"no generic credential named {error.Subject} in Windows Credential Manager",
        _ => error.Code,
    };
}

/// <summary>Finds, refuses and parses the config file.</summary>
public static class ConfigFile
{
    public static Result<(ModelConfig Config, string Path), BindingError> Load(CliHost host, string? explicitPath, string? repo)
    {
        ArgumentNullException.ThrowIfNull(host);
        var path = explicitPath is null ? CliPaths.DefaultConfigFile(host) : Path.GetFullPath(explicitPath, host.CurrentDirectory);
        if (path is null)
        {
            return new BindingError("config_location_unknown");
        }
        // Keys never live in the repo: a config inside the target repository is refused, whatever it holds.
        if (repo is not null && CliPaths.IsInside(path, Path.GetFullPath(repo, host.CurrentDirectory), host.IsWindows))
        {
            return new BindingError("config_in_repo", path);
        }
        if (!File.Exists(path))
        {
            return new BindingError("config_not_found", path);
        }
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new BindingError("config_unreadable", path);
        }
        var parsed = ModelConfigLoader.Parse(json);
        if (!parsed.TryGetValue(out var config))
        {
            return parsed.Error;
        }
        return (config, path);
    }
}
