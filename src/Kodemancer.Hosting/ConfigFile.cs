using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Hosting;

/// <summary>Per-OS locations of the config file and the user data folder.</summary>
public static class HostPaths
{
    /// <summary>Windows <c>%APPDATA%\Kodemancer\config.json</c>; else <c>$XDG_CONFIG_HOME/kodemancer/config.json</c> or <c>~/.config/kodemancer/config.json</c>.</summary>
    public static string? DefaultConfigFile(HostContext host) => ConfigDirectory(host) is { } dir ? Path.Combine(dir, "config.json") : null;

    public static string? ConfigDirectory(HostContext host)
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

    /// <summary>
    /// M3-27: the per-user local data folder: Windows <c>%LOCALAPPDATA%\Kodemancer</c>; else <c>$XDG_DATA_HOME/kodemancer</c>
    /// or <c>~/.local/share/kodemancer</c>. Null when none of those is set.
    /// </summary>
    public static string? DataDirectory(HostContext host) => SessionsDirectory(host) is { } s ? Path.GetDirectoryName(s) : null;

    /// <summary>Windows <c>%LOCALAPPDATA%\Kodemancer\sessions</c>; else <c>$XDG_DATA_HOME/kodemancer/sessions</c> or <c>~/.local/share/kodemancer/sessions</c>.</summary>
    public static string? SessionsDirectory(HostContext host)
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

/// <summary>
/// Resolves <c>credman:TARGET</c> key references through <see cref="HostContext.Credentials"/> (M1-19: keys live only in
/// Windows Credential Manager). Errors name the connection, never a key.
/// </summary>
public sealed class KeyResolver(HostContext host)
{
    /// <summary>The Credential Manager target of a key reference, or null when it is not <c>credman:</c>.</summary>
    public static string? Target(string keyRef)
    {
        ArgumentNullException.ThrowIfNull(keyRef);
        return keyRef.StartsWith("credman:", StringComparison.Ordinal) ? keyRef["credman:".Length..] : null;
    }

    public Result<SecretValue, BindingError> Resolve(string keyRef, string connectionId)
    {
        ArgumentNullException.ThrowIfNull(keyRef);
        // The loader already held user-written keyRefs to ValidKeyRef; the default target from the id only to
        // Credential Manager's limits, so the same check here keeps every loaded keyRef resolvable (M1-19).
        if (Target(keyRef) is not { } target || !ModelConfigLoader.ValidTarget(target))
        {
            return new BindingError("invalid_key_ref", connectionId);
        }
        if (host.Credentials is not { } store)
        {
            return new BindingError("credman_unsupported", connectionId);
        }
        string? stored;
        try
        {
            stored = store.Read(target);
        }
        catch (CredentialStoreException e)
        {
            return new BindingError("credman_failed", $"{connectionId} (Win32 error {e.Error})");
        }
        return string.IsNullOrWhiteSpace(stored) ? new BindingError("credman_missing", connectionId) : Found(stored);
    }

    /// <summary>A resolved key is registered for exact-match redaction for the rest of the process (LTP-077).</summary>
    private static SecretValue Found(string raw)
    {
        var key = raw.Trim();
        Kodemancer.Core.Permissions.SecretRedactor.Register(key);
        return new SecretValue(key);
    }

    /// <summary>Plain-language reason for a key error (names only).</summary>
    public static string Describe(BindingError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Code switch
        {
            "credman_unsupported" => $"the key of connection {error.Subject} lives in Windows Credential Manager, and this is not Windows",
            "credman_missing" => $"no key stored for connection {error.Subject}; run `kodemancer key set {error.Subject}`",
            "credman_failed" => $"Windows Credential Manager could not be read for connection {error.Subject}",
            _ => error.Code,
        };
    }
}

/// <summary>Finds, refuses and parses the config file.</summary>
public static partial class ConfigFile
{
    /// <summary>The config, its path and the hash of the bytes read (what <see cref="Save"/> compares against).</summary>
    public static Result<(ModelConfig Config, string Path, string Hash), BindingError> Load(HostContext host, string? explicitPath, string? repo)
    {
        ArgumentNullException.ThrowIfNull(host);
        var path = explicitPath is null ? HostPaths.DefaultConfigFile(host) : Path.GetFullPath(explicitPath, host.CurrentDirectory);
        if (path is null)
        {
            return new BindingError("config_location_unknown");
        }
        // Keys never live in the repo: a config inside the target repository is refused, whatever it holds.
        if (repo is not null && HostPaths.IsInside(path, Path.GetFullPath(repo, host.CurrentDirectory), host.IsWindows))
        {
            return new BindingError("config_in_repo", path);
        }
        if (!File.Exists(path))
        {
            return new BindingError("config_not_found", path);
        }
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new BindingError("config_unreadable", path);
        }
        var parsed = ModelConfigLoader.Parse(Decode(bytes));
        if (!parsed.TryGetValue(out var config))
        {
            return parsed.Error;
        }
        return (config, path, Kodemancer.Core.Delivery.AtomicFile.Hash(bytes));
    }

    /// <summary>The text of the file's bytes as <see cref="File.ReadAllText(string)"/> reads it (a byte order mark is honoured and dropped).</summary>
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
