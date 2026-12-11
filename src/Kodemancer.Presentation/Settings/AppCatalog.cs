using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting.Catalog;

namespace Kodemancer.Presentation.Settings;

/// <summary>What a model lookup found: its entry (null when the catalog has none) and whether a fetch ran and failed.</summary>
/// <param name="Provider">The connection's models.dev provider; null when unknown (nothing can be looked up).</param>
public sealed record CatalogLookup(ModelCatalog Catalog, string? Provider, CatalogModel? Entry, bool Fetched, string? FetchError);

/// <summary>
/// M3-15 (the M3-27 app part): the app's one catalog, thread-safe. Hosting's <see cref="CatalogService"/> keeps unsynchronised
/// state and reads the disk on first use, so every call runs on the thread pool, one at a time (never the UI thread's network
/// or disk); callers marshal the result back through their dispatcher. A model picked in Settings that the catalog does not
/// have is fetched for at once, once per (provider, model) for the app's life, so a long-lived app still fetches for a model
/// picked later (unlike <see cref="CatalogService.EnsureConfiguredAsync"/>, once per service). Tests and UI scenes pass a
/// service with an offline handler and a temp folder: never the real models.dev.
/// </summary>
public sealed class AppCatalog(CatalogService service) : IDisposable
{
    private readonly CatalogService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<(string Provider, string Model)> _asked = [];
    private ModelCatalog? _last;

    /// <summary>The catalog last read (the embedded snapshot until <see cref="LoadAsync"/> ran); safe from any thread.</summary>
    public ModelCatalog Last => Volatile.Read(ref _last) ?? ModelCatalog.Empty;

    /// <summary>
    /// M3-15 review F-03: makes <see cref="Last"/> the catalog in force (the local copy, else the bundled snapshot) when nothing
    /// was read yet, from disk only and without waiting for a fetch in flight, so prices and model lists show while it runs.
    /// Call it off the UI thread.
    /// </summary>
    public ModelCatalog Prime()
    {
        if (Volatile.Read(ref _last) is { } last)
            return last;
        Interlocked.CompareExchange(ref _last, _service.Current, null);
        return Last;
    }

    /// <summary>The catalog in force (local copy, else the snapshot), read off the UI thread.</summary>
    public Task<ModelCatalog> LoadAsync(CancellationToken ct) => RunAsync(() => Task.FromResult(_service.Current), ct);

    /// <summary>A refresh when the copy is older than a day (Hosting's rule, its backoff included).</summary>
    public Task<ModelCatalog> EnsureFreshAsync(CancellationToken ct) =>
        RunAsync(async () => (await _service.EnsureFreshAsync(ct).ConfigureAwait(false)).Catalog, ct);

    /// <summary>
    /// The catalog entry of <paramref name="model"/> on <paramref name="connection"/>, fetching the live catalog at once when it is
    /// not cached (owner, M3-27: "fetched at once when a configured model is not in it"). A failed fetch keeps the catalog in force.
    /// </summary>
    public Task<CatalogLookup> LookUpAsync(ConnectionConfig connection, string model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var provider = TierResolver.CatalogProvider(connection);
        return RunAsync(async () =>
        {
            var current = _service.Current;
            if (provider is null)
                return new CatalogLookup(current, null, null, false, null);
            if (current.Find(provider, model) is { } entry)
                return new CatalogLookup(current, provider, entry, false, null);
            // Asked once per model per app run, and not again right after a fetch (Hosting's floor for unknown models).
            // Review note 6: the floor first, so a model asked right after a fetch can still be asked once later.
            if (_service.Age is { } age && age < CatalogService.UnknownModelFloor || !_asked.Add((provider, model)))
                return new CatalogLookup(current, provider, null, false, null);
            var refreshed = await _service.RefreshAsync(ct).ConfigureAwait(false);
            return new CatalogLookup(refreshed.Catalog, provider, refreshed.Catalog.Find(provider, model), refreshed.Fetched, refreshed.Error);
        }, ct);
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct) where T : class
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await Task.Run(work, ct).ConfigureAwait(false);
            Volatile.Write(ref _last, result switch
            {
                ModelCatalog c => c,
                CatalogLookup l => l.Catalog,
                _ => _last,
            });
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
