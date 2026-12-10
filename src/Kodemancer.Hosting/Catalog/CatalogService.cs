using System.Net;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;

namespace Kodemancer.Hosting.Catalog;

/// <summary>What a load or refresh gave: the catalog in force, whether a fetch ran, and its failure code when it failed.</summary>
/// <param name="Error">Null when no fetch ran (and none is held back) or it succeeded; else, also when <see cref="BackedOff"/>, a stable code (<c>catalog_fetch_failed</c>, <c>catalog_fetch_timeout</c>,
/// <c>catalog_fetch_http_503</c>, <c>catalog_too_large</c>, <c>catalog_invalid</c>, <c>catalog_empty</c>, <c>catalog_suspicious</c>,
/// <c>catalog_save_failed</c> (the fresh catalog is in force but not saved), <c>catalog_no_data_folder</c>).</param>
public sealed record CatalogRefresh(ModelCatalog Catalog, bool Fetched, string? Error)
{
    public bool Failed => Error is not null;

    /// <summary>
    /// M3-27 review note 1: no fetch ran because one failed less than <see cref="CatalogService.FailureBackoff"/> ago;
    /// <see cref="Error"/> is that failure's code.
    /// </summary>
    public bool BackedOff { get; init; }
}

/// <summary>
/// M3-27, owner Decision Log 2026-12-10 (live catalog): prices and limits come from models.dev at run time. The local copy
/// (<see cref="CatalogStore"/>) is used when readable, else the embedded snapshot. It is refreshed when older than
/// <see cref="MaxAge"/> (<see cref="EnsureFreshAsync"/>, at app start or before a run) and fetched at once, a single time per
/// service, when a configured model is not in it (<see cref="EnsureConfiguredAsync"/>). The fetch is one GET, bounded in size
/// and time, without keys or telemetry headers; a failed fetch or a bad document never replaces a good copy and never blocks
/// a run: the caller gets the old catalog and the failure code.
/// </summary>
public sealed class CatalogService
{
    public const string DefaultUrl = "https://models.dev/api.json";
    public const long DefaultMaxBytes = 20L * 1024 * 1024;
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A model still missing from a copy younger than this is not fetched for again: the CLI builds one service per command,
    /// so without it a model models.dev does not list (a local name, a fine-tune) would cost a full fetch on every command.
    /// </summary>
    public static readonly TimeSpan UnknownModelFloor = TimeSpan.FromHours(1);

    /// <summary>
    /// M3-27 review note 1: after a failed fetch, the automatic refreshes (<see cref="EnsureFreshAsync"/>,
    /// <see cref="EnsureConfiguredAsync"/>) wait this long before trying again, so an offline user does not pay the timeout on
    /// every command. <see cref="RefreshAsync"/> (<c>catalog refresh</c>) always tries.
    /// </summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromHours(1);

    /// <summary>
    /// M3-27 review note 4: a fetched document with fewer models than this never replaces a local copy that has at least this
    /// many, and one with fewer than half the copy's models never replaces it either (<c>catalog_suspicious</c>): a truncated
    /// or wrong document must not shrink a good catalog.
    /// </summary>
    public const int DefaultMinModels = 20;

    private readonly CatalogStore? _store;
    private readonly Func<HttpMessageHandler> _handler;
    private readonly TimeProvider _time;
    private readonly ModelCatalog _snapshot;
    private ModelCatalog? _current;
    private int? _copyModels; // the local copy's own models (fallback entries not counted); null when no copy is in force
    private bool _fetchedForUnknown;

    public CatalogService(string? folder, Func<HttpMessageHandler>? handler, TimeProvider? time = null, ModelCatalog? snapshot = null)
    {
        _store = folder is null ? null : new CatalogStore(folder);
        _handler = handler ?? DefaultHandler;
        _time = time ?? TimeProvider.System;
        _snapshot = snapshot ?? (ModelCatalog.LoadSnapshot().TryGetValue(out var s) ? s : ModelCatalog.Empty);
    }

    /// <summary>The service of a host: its catalog folder (default: the per-user data folder), HTTP handler and clock.</summary>
    public static CatalogService For(HostContext host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new CatalogService(host.CatalogFolder ?? HostPaths.DataDirectory(host), host.CatalogHandler, host.Time);
    }

    public string Url { get; init; } = DefaultUrl;

    public long MaxBytes { get; init; } = DefaultMaxBytes;

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public int MinModels { get; init; } = DefaultMinModels;

    /// <summary>Where the local copy lives; null when no data folder is known (then only the snapshot is used, nothing is fetched).</summary>
    public string? CopyPath => _store?.Path;

    /// <summary>The catalog in force: the local copy if readable, else the embedded snapshot. Reads the disk once.</summary>
    public ModelCatalog Current => _current ??= LoadCurrent();

    private ModelCatalog LoadCurrent()
    {
        var copy = _store?.Load();
        _copyModels = copy?.Models.Count;
        return copy?.WithFallback(_snapshot) ?? _snapshot;
    }

    /// <summary>How old the catalog in force is; null for the snapshot (never fetched).</summary>
    public TimeSpan? Age => Current.Provenance.FetchedAt is { } at ? _time.GetUtcNow() - at : null;

    /// <summary>Refreshes when the catalog in force is the snapshot or a copy older than <see cref="MaxAge"/>; otherwise no fetch.</summary>
    public Task<CatalogRefresh> EnsureFreshAsync(CancellationToken ct) =>
        Age is { } age && age < MaxAge ? Task.FromResult(new CatalogRefresh(Current, false, null))
        : BackedOff() is { } backedOff ? Task.FromResult(backedOff) : RefreshAsync(ct);

    /// <summary>The answer of an automatic refresh while a recent failure holds it back; null when a fetch may run.</summary>
    private CatalogRefresh? BackedOff() =>
        _store?.LastFailure() is { } last && _time.GetUtcNow() - last.At is var since && since >= TimeSpan.Zero && since < FailureBackoff
            ? new CatalogRefresh(Current, false, last.Code) { BackedOff = true }
            : null;

    /// <summary>
    /// Fetches at once (a single time for this service) when a tier of <paramref name="config"/> names a model its connection's
    /// models.dev provider does not list. A connection whose provider is unknown is skipped: a fetch cannot help it; so is a
    /// copy fetched less than <see cref="UnknownModelFloor"/> ago.
    /// </summary>
    public Task<CatalogRefresh> EnsureConfiguredAsync(ModelConfig config, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(config);
        var missing = Missing(config, Current);
        var recent = Age is { } age && age < UnknownModelFloor;
        if (missing.Count == 0 || _fetchedForUnknown || recent)
        {
            return Task.FromResult(new CatalogRefresh(Current, false, null));
        }
        return BackedOff() is { } backedOff ? Task.FromResult(backedOff) : FetchForUnknownAsync(ct);
    }

    /// <summary>
    /// Review round 2 note 1: when a configured model is missing but the copy is younger than <see cref="UnknownModelFloor"/>
    /// (so no fetch was made for it), the hint to say where "not in catalog" or <c>price_unknown</c> shows; null otherwise.
    /// </summary>
    public static string? RecentFetchHint(ModelCatalog catalog, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.Provenance.FetchedAt is not { } at || now - at is var age && (age < TimeSpan.Zero || age >= UnknownModelFloor))
        {
            return null;
        }
        return $"catalog fetched {Math.Max(0, (int)age.TotalMinutes)} min ago; `kodemancer catalog refresh` to retry";
    }

    /// <summary>The configured (connection, model) pairs the catalog has no entry for, provider known.</summary>
    public static IReadOnlyList<(string Connection, string Model)> Missing(ModelConfig config, ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(catalog);
        return config.Tiers.Values
            .Select(b => (Binding: b, Connection: config.Connection(b.Connection)))
            .Where(x => x.Connection is not null && TierResolver.CatalogProvider(x.Connection) is { } p && catalog.Find(p, x.Binding.Model) is null)
            .Select(x => (x.Connection!.Id, x.Binding.Model)).Distinct().ToList();
    }

    private async Task<CatalogRefresh> FetchForUnknownAsync(CancellationToken ct)
    {
        _fetchedForUnknown = true;
        return await RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Forces one fetch (<c>catalog refresh</c>), whatever the backoff. On failure the catalog in force is kept, the code
    /// returned and the failure recorded for the backoff; a success clears it. Caller cancellation is thrown, never coded.
    /// </summary>
    /// <param name="acceptSmaller">Review round 2 note 2: the person's explicit override of <c>catalog_suspicious</c>
    /// (<c>catalog refresh --accept-smaller</c>); never set by an automatic refresh.</param>
    public async Task<CatalogRefresh> RefreshAsync(CancellationToken ct, bool acceptSmaller = false)
    {
        if (_store is null)
        {
            return new CatalogRefresh(Current, false, "catalog_no_data_folder");
        }
        var result = await FetchAndApplyAsync(_store, acceptSmaller, ct).ConfigureAwait(false);
        if (result.Error is { } code && code != "catalog_save_failed")
        {
            _store.RecordFailure(_time.GetUtcNow(), code);
        }
        else
        {
            _store.ClearFailure();
        }
        return result;
    }

    private async Task<CatalogRefresh> FetchAndApplyAsync(CatalogStore store, bool acceptSmaller, CancellationToken ct)
    {
        var old = Current; // loads the copy in force, and its own model count
        var fetched = await FetchAsync(ct).ConfigureAwait(false);
        if (!fetched.TryGetValue(out var bytes))
        {
            return new CatalogRefresh(old, true, fetched.Error);
        }
        var parsed = ModelCatalog.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        if (!parsed.TryGetValue(out var catalog))
        {
            return new CatalogRefresh(old, true, "catalog_invalid");
        }
        if (catalog.Models.Count == 0)
        {
            return new CatalogRefresh(old, true, "catalog_empty"); // e.g. {"error": ...}: never replaces a good copy
        }
        if (!acceptSmaller && _copyModels is { } before && (catalog.Models.Count * 2 < before || (catalog.Models.Count < MinModels && before >= MinModels)))
        {
            return new CatalogRefresh(old, true, "catalog_suspicious"); // far fewer models than the copy: kept
        }
        var now = _time.GetUtcNow();
        var saved = store.Save(bytes, now, Url);
        _copyModels = catalog.Models.Count;
        _current = catalog.WithProvenance(new CatalogProvenance(CatalogProvenance.LocalCopy, Url, now)).WithFallback(_snapshot);
        return new CatalogRefresh(_current, true, saved.IsSuccess ? null : saved.Error);
    }

    private async Task<Kodemancer.Core.Models.Result<byte[], string>> FetchAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            using var client = new HttpClient(_handler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Get, Url);
            request.Headers.UserAgent.ParseAdd("Kodemancer"); // no keys, no telemetry headers
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return "catalog_fetch_http_" + (int)response.StatusCode;
            }
            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                return "catalog_too_large";
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    return "catalog_too_large"; // counted while streaming, whatever Content-Length said
                }
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "catalog_fetch_timeout";
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            // M3-27 review F-01: whatever the fetch throws (HttpRequestException, IOException, the InvalidDataException of a
            // corrupt gzip body under automatic decompression...) is a coded failure, never an internal error; the old copy
            // stays. Caller cancellation stays cancellation (an aborted socket can surface as IOException).
            ct.ThrowIfCancellationRequested();
            return "catalog_fetch_failed";
        }
    }

    private static SocketsHttpHandler DefaultHandler() => new SocketsHttpHandler
    {
        // The system proxy settings apply (SocketsHttpHandler's default), as for model calls.
        AutomaticDecompression = DecompressionMethods.All,
        MaxAutomaticRedirections = 3,
    };
}
