using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting;

/// <summary>M3-15: what Settings can say about a connection's key without ever reading it out.</summary>
public enum KeyState
{
    /// <summary>The connection takes no key (<c>keyRef: none</c>, a local server).</summary>
    NotNeeded,

    Saved,

    /// <summary>Nothing stored under its target (<c>credman_missing</c>).</summary>
    Missing,

    /// <summary>No credential store on this system (<c>credman_unsupported</c>).</summary>
    Unsupported,

    /// <summary>Credential Manager failed (<c>credman_failed</c>) or the keyRef is invalid.</summary>
    Failed,
}

/// <summary>A key save's outcome: null <see cref="Code"/> when stored; <see cref="Warning"/> is a shape warning (stored anyway).</summary>
public sealed record KeySave(string? Code, string? Warning)
{
    public bool Stored => Code is null;
}

/// <summary>
/// M3-15 (M1-19): the app writes a key straight to Windows Credential Manager through <see cref="HostContext.Credentials"/>,
/// with the CLI's <c>key set</c> rules: refused when empty (<c>key_empty</c>), too long (<c>key_too_long</c>) or the
/// connection reads a target Kodemancer does not own (<c>key_target_foreign</c>); an unexpected shape is a warning only
/// (<see cref="KeyChecks.ShapeWarning"/>). The key is registered for redaction before the write and never returned, logged or
/// echoed; codes name the connection at most. Never reads environment variables.
/// </summary>
public static class ConnectionKeys
{
    public const string TargetPrefix = "Kodemancer/";
    public const int MaxKeyChars = 1280;
    public const string KeyEmpty = "key_empty";
    public const string KeyTooLong = "key_too_long";
    public const string TargetForeign = "key_target_foreign";
    public const string NoKeyNeeded = "key_not_needed";

    public static KeyState State(HostContext host, ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.KeyRef is not { } keyRef)
            return KeyState.NotNeeded;
        return new KeyResolver(host).Resolve(keyRef, connection.Id) switch
        {
            { IsSuccess: true } => KeyState.Saved,
            { Error.Code: "credman_missing" } => KeyState.Missing,
            { Error.Code: "credman_unsupported" } => KeyState.Unsupported,
            _ => KeyState.Failed,
        };
    }

    /// <summary>Stores <paramref name="key"/> (trimmed) for <paramref name="connection"/>; the caller clears its own copy.</summary>
    public static KeySave Save(HostContext host, ConnectionConfig connection, string key)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(connection);
        var trimmed = (key ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return new KeySave(KeyEmpty, null);
        if (trimmed.Length > MaxKeyChars)
            return new KeySave(KeyTooLong, null);
        if (connection.KeyRef is null)
            return new KeySave(NoKeyNeeded, null);
        if (KeyResolver.Target(connection.KeyRef) is not { } target || !target.StartsWith(TargetPrefix, StringComparison.Ordinal))
            return new KeySave(TargetForeign, null);
        if (host.Credentials is not { } store)
            return new KeySave("credman_unsupported", null);
        // Registered before the write, so even an unexpected failure message cannot carry it (LTP-077).
        Core.Permissions.SecretRedactor.Register(trimmed);
        var warning = KeyChecks.ShapeWarning(connection, trimmed);
        try
        {
            store.Write(target, trimmed);
        }
        catch (Exception ex) when (ex is CredentialStoreException or ArgumentException)
        {
            return new KeySave("credman_failed", null);
        }
        return new KeySave(null, warning);
    }

    /// <summary>
    /// Tests one connection with <paramref name="model"/> through the same path as <c>config check --test-keys</c>: a config
    /// holding only this connection, bound to the Standard tier, one short request. No tier of the real config is needed, so
    /// a service just added can be tested.
    /// </summary>
    public static async Task<KeyTestResult> TestAsync(HostContext host, ConnectionConfig connection, string model, Core.Catalog.ModelCatalog catalog,
        TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var config = new ModelConfig(new EquatableList<ConnectionConfig>([connection]),
            new Dictionary<Tier, TierBinding> { [Tier.Standard] = new(connection.Id, model, null) }, ReviewBinding.Default);
        var results = await KeyChecks.TestAsync(host, config, new ModelBinder(config, catalog, host, null), timeout, ct).ConfigureAwait(false);
        return results[0];
    }
}
