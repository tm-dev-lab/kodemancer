using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;

namespace Kodemancer.Presentation.Settings;

/// <summary>Tests one connection with one model (the app: one short request through Hosting; tests and UI scenes: canned).</summary>
public delegate Task<KeyTestResult> ConnectionTester(ConnectionConfig connection, string model, ModelCatalog catalog, CancellationToken ct);

/// <summary>
/// M3-15: what Settings takes from outside, so tests swap each one. <see cref="Host"/> carries the config location (its
/// environment) and the credential store (Windows Credential Manager in the app; the in-memory store in tests and scenes, never
/// the real one). Keys are never read from environment variables (M1-19): <see cref="ConnectionKeys"/> reads the store only.
/// </summary>
/// <param name="ConfigPath">An explicit config file; null is the user's (<see cref="HostPaths.DefaultConfigFile"/>).</param>
public sealed record SettingsServices(HostContext Host, AppCatalog Catalog, ConnectionTester Tester, string? ConfigPath = null)
{
    /// <summary>The time one Test may take: the transport may retry a busy service within it (M3-25 review).</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The real tester: <see cref="ConnectionKeys.TestAsync"/>, one minimal request.</summary>
    public static ConnectionTester RealTester(HostContext host) =>
        (connection, model, catalog, ct) => ConnectionKeys.TestAsync(host, connection, model, catalog, TestTimeout, ct);

    /// <summary>
    /// What the shell gets when nothing is passed (the view-model tests): no config folder, no credential store, a catalog with
    /// no folder (so nothing is fetched) and a tester that never calls anything.
    /// </summary>
    public static SettingsServices Inert { get; } = new(
        new HostContext { GetEnv = _ => null, Credentials = null },
        new AppCatalog(new CatalogService(null, () => new RefusingHandler())),
        (c, m, _, _) => Task.FromResult(new KeyTestResult(c.Id, m, KeyTestStatus.Failed, "not_configured")));

    /// <summary>The words <c>--settings-scene</c> takes: the canned answer of every Test.</summary>
    public static bool IsSceneAnswer(string? word) => word is "ok" or "refused" or "unreachable" or "credit";

    /// <summary>
    /// UI scenes (<c>--settings-scene</c>): keys in memory only (never Windows Credential Manager), the catalog offline in the
    /// scene's data folder (never models.dev) and every Test answered with <paramref name="answer"/> (never a provider). A
    /// service with a remembered test result gets a fake key, so the scene's "Works" rows read as they would after a real test.
    /// </summary>
    public static SettingsServices ForScene(string answer, string dataDir, Func<string, string?> getEnv)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDir);
        var host = new HostContext { GetEnv = getEnv, Credentials = new MemoryCredentialStore() };
        var catalog = new AppCatalog(new CatalogService(Path.Combine(dataDir, "catalog"), () => new RefusingHandler()));
        if (ConfigFile.Load(host, null, repo: null).TryGetValue(out var file))
        {
            var log = new ConnectionTestLog(dataDir);
            foreach (var connection in file.Config.Connections.Where(c => c.KeyRef is not null && log.For(c) is not null))
                _ = ConnectionKeys.Save(host, connection, "sk-" + "scene-" + connection.Id + "-0123456789abcdef");
        }
        var (status, code) = answer switch
        {
            "refused" => (KeyTestStatus.Refused, "http_401"),
            "unreachable" => (KeyTestStatus.Unreachable, "connect_failed"),
            "credit" => (KeyTestStatus.Failed, "limit_billing"),
            _ => (KeyTestStatus.Ok, "ok"),
        };
        return new SettingsServices(host, catalog, (c, m, _, _) => Task.FromResult(new KeyTestResult(c.Id, m, status, code)));
    }

    /// <summary>An HTTP handler that answers nothing: the offline catalog of tests and UI scenes.</summary>
    public sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline (tests and UI scenes never reach models.dev)");
    }
}

/// <summary>
/// A key store that lives only in memory, for UI scenes (<c>--memory-keys</c>) so a scene never touches Windows Credential
/// Manager. Thread-safe; nothing is written anywhere.
/// </summary>
public sealed class MemoryCredentialStore : ICredentialStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _items = new(StringComparer.OrdinalIgnoreCase);

    public string? Read(string target) => _items.GetValueOrDefault(target);

    public void Write(string target, string secret) => _items[target] = secret;

    public bool Delete(string target) => _items.TryRemove(target, out _);
}
