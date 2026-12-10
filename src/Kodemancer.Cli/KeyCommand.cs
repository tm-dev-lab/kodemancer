using Kodemancer.Core.Binding;
using Kodemancer.Hosting;

namespace Kodemancer.Cli;

/// <summary>
/// <c>kodemancer key set|list|remove</c> (M1-19): provider keys live only in Windows Credential Manager, written by
/// Kodemancer. A key is never printed or logged; these commands open no session log.
/// </summary>
public static class KeyCommand
{
    /// <summary>The prefix of the targets Kodemancer writes; a user-written <c>credman:</c> target is read only.</summary>
    public const string TargetPrefix = "Kodemancer/";

    /// <summary>CRED_MAX_CREDENTIAL_BLOB_SIZE holds 1280 UTF-16 characters.</summary>
    public const int MaxKeyChars = 1280;

    /// <summary>M3-25: an empty or whitespace-only key is refused.</summary>
    public const string KeyEmpty = "key_empty";

    public static int Set(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        if (Writable(cli, host, out var store, out var connection, out var target, out var config) is { } failed)
        {
            return failed;
        }
        if (host.Input.IsInteractive)
        {
            host.Err.Write($"Key for connection {connection} (input hidden): ");
        }
        var key = host.Input.ReadSecret()?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            host.Err.WriteLine($"error: {KeyEmpty}: the key is empty; nothing stored");
            return ExitCodes.Usage;
        }
        if (key.Length > MaxKeyChars)
        {
            host.Err.WriteLine($"error: the key is longer than Windows Credential Manager allows ({MaxKeyChars} characters); nothing stored");
            return ExitCodes.Usage;
        }
        // Registered before the write, so even an unexpected failure message cannot carry it (LTP-077).
        Kodemancer.Core.Permissions.SecretRedactor.Register(key);
        // M3-25: an unexpected shape is a warning, never a refusal (labs change formats); the key is never echoed.
        if (config.Connection(connection) is { } c && KeyChecks.ShapeWarning(c, key) is { } shape)
        {
            host.Err.WriteLine($"warning: {shape}: keys for connection {connection} usually start with \"{KeyChecks.ExpectedPrefix(c)}\"; "
                + "stored anyway. Check it with `kodemancer config check --test-keys`");
        }
        return Guarded(host, () =>
        {
            store.Write(target, key);
            host.Out.WriteLine($"key stored for connection {connection} ({target})");
            return ExitCodes.Done;
        });
    }

    public static int List(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        if (Load(cli, host, out var config) is { } failed)
        {
            return failed;
        }
        if (host.Credentials is not { } store)
        {
            return Unsupported(host);
        }
        return Guarded(host, () =>
        {
            foreach (var c in config.Connections)
            {
                if (c.KeyRef is null || KeyResolver.Target(c.KeyRef) is not { } target)
                {
                    host.Out.WriteLine($"{c.Id}  -  no key (keyRef none)");
                    continue;
                }
                host.Out.WriteLine($"{c.Id}  {target}  {(string.IsNullOrWhiteSpace(store.Read(target)) ? "missing" : "set")}");
            }
            return ExitCodes.Done;
        });
    }

    public static int Remove(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        if (Writable(cli, host, out var store, out var connection, out var target, out _) is { } failed)
        {
            return failed;
        }
        return Guarded(host, () =>
        {
            host.Out.WriteLine(store.Delete(target) ? $"removed: {connection} ({target})" : $"not set: {connection} ({target})");
            return ExitCodes.Done;
        });
    }

    /// <summary>Checks shared by set and remove: config, store, connection and a Kodemancer-owned target.</summary>
    private static int? Writable(CliArgs cli, CliHost host, out ICredentialStore store, out string connection, out string target, out ModelConfig config)
    {
        store = null!;
        connection = cli.Connection ?? string.Empty;
        target = string.Empty;
        if (Load(cli, host, out config) is { } failed)
        {
            return failed;
        }
        if (host.Credentials is not { } s)
        {
            return Unsupported(host);
        }
        store = s;
        if (config.Connection(connection) is not { } c)
        {
            host.Err.WriteLine($"error: no connection `{connection}` in the config (see `kodemancer key list`)");
            return ExitCodes.Usage;
        }
        if (c.KeyRef is null || KeyResolver.Target(c.KeyRef) is not { } t)
        {
            host.Err.WriteLine($"error: connection {connection} has keyRef none and takes no key");
            return ExitCodes.Usage;
        }
        if (!t.StartsWith(TargetPrefix, StringComparison.Ordinal))
        {
            host.Err.WriteLine($"error: connection {connection} reads the credential {t} named in its keyRef; Kodemancer only manages "
                + $"{TargetPrefix}<connection>. Remove the keyRef to use {ModelConfigLoader.DefaultTarget(connection)}, or manage {t} yourself");
            return ExitCodes.Usage;
        }
        target = t;
        return null;
    }

    private static int? Load(CliArgs cli, CliHost host, out ModelConfig config)
    {
        config = null!;
        var loaded = ConfigFile.Load(host.Context, cli.Config, repo: null);
        if (!loaded.TryGetValue(out var file))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(loaded.Error));
            return ExitCodes.Usage;
        }
        config = file.Config;
        return null;
    }

    private static int Unsupported(CliHost host)
    {
        host.Err.WriteLine("error: credman_unsupported: keys live in Windows Credential Manager, and this is not Windows");
        return ExitCodes.Usage;
    }

    private static int Guarded(CliHost host, Func<int> action)
    {
        try
        {
            return action();
        }
        catch (CredentialStoreException e)
        {
            host.Err.WriteLine("error: " + e.Message);
            return ExitCodes.Internal;
        }
    }
}
