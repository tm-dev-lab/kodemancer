using System.Globalization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;

namespace Kodemancer.Cli;

/// <summary><c>kodemancer models</c>: the catalog, with limits, prices (USD per million tokens) and lab.</summary>
public static class ModelsCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var catalog = await CliApp.CatalogAsync(host, null, ct).ConfigureAwait(false);
        var models = catalog.Models
            .Where(m => cli.Provider is null || string.Equals(m.Provider, cli.Provider, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Provider, StringComparer.Ordinal).ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
        if (models.Count == 0)
        {
            host.Err.WriteLine(cli.Provider is null ? "the catalog is empty" : $"no models for provider `{cli.Provider}`");
            return ExitCodes.Usage;
        }
        host.Out.WriteLine($"{"PROVIDER",-12} {"MODEL",-34} {"LAB",-10} {"CONTEXT",9} {"MAX OUT",8} {"IN $/M",8} {"OUT $/M",8}");
        foreach (var m in models)
        {
            host.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{m.Provider,-12} {m.Id,-34} {m.Lab ?? "?",-10} {N(m.ContextWindow),9} {N(m.MaxOutputTokens),8} {P(m.Pricing?.InputPerMTok),8} {P(m.Pricing?.OutputPerMTok),8}"));
        }
        return ExitCodes.Done;
    }

    private static string N(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "?";

    private static string P(decimal? p) => p?.ToString("0.###", CultureInfo.InvariantCulture) ?? "?";
}

/// <summary>
/// <c>kodemancer config check</c>: validates the config, reports key availability per connection (never a key),
/// resolves every tier and the reviewer (cross-lab rule).
/// </summary>
public static class ConfigCheckCommand
{
    /// <summary>M3-25: how long one <c>--test-keys</c> request may take.</summary>
    public static readonly TimeSpan KeyTestTimeout = TimeSpan.FromSeconds(30);

    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var loaded = ConfigFile.Load(host.Context, cli.Config, repo: null);
        if (!loaded.TryGetValue(out var file))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(loaded.Error));
            return ExitCodes.Usage;
        }
        var config = file.Config;
        host.Out.WriteLine("config: " + file.Path);
        // M3-27: a configured model not in the catalog is fetched at once; the source and age are shown.
        var catalog = await CliApp.CatalogAsync(host, config, ct).ConfigureAwait(false);
        host.Out.WriteLine("catalog: " + PriceNotes.Describe(catalog.Provenance, host.Time.GetUtcNow()) + $", {catalog.Models.Count} models");
        var binder = new ModelBinder(config, catalog, host.Context, onNotice: null);
        var floorHint = MissingHint(config, catalog, host.Time.GetUtcNow());
        var ok = true;
        host.Out.WriteLine("connections:");
        foreach (var c in config.Connections)
        {
            var problem = binder.KeyProblem(c);
            var key = c.KeyRef is null ? "no key (keyRef none)" : problem is null ? $"key available ({c.KeyRef})" : $"KEY MISSING ({c.KeyRef}): {KeyResolver.Describe(problem)}";
            ok &= problem is null;
            host.Out.WriteLine($"  {c.Id}: {c.Protocol}, {c.BaseUrl ?? "default URL"}, {key}");
        }
        host.Out.WriteLine("tiers:");
        foreach (var tier in Enum.GetValues<Tier>())
        {
            if (!config.Tiers.ContainsKey(tier))
            {
                host.Out.WriteLine($"  {Name(tier)}: not configured");
                continue;
            }
            var r = binder.Resolve(tier);
            ok &= r.IsSuccess;
            host.Out.WriteLine($"  {Name(tier)}: " + (r.TryGetValue(out var m) ? Describe(m) : "ERROR " + CliApp.Describe(r.Error)));
            if (m is { Pricing: null })
            {
                host.Out.WriteLine("    " + PriceNotes.NoPriceFound(m.Model, m.ConnectionId));
                if (floorHint(m) is { } hint)
                    host.Out.WriteLine("    " + hint);
            }
            else if (m is not null && PriceNotes.UnverifiedFallback(m, catalog) is { } unverified)
                host.Out.WriteLine("    " + unverified); // M3-27 review F-03
        }
        if (config.Tiers.ContainsKey(Tier.Standard))
        {
            var reviewer = binder.Resolver.ResolveReviewer(Tier.Standard);
            ok &= reviewer.IsSuccess;
            var rule = config.Review.RequireDifferentLab ? "different lab required" : "same lab allowed";
            host.Out.WriteLine($"reviewer (executor standard, {rule}): "
                + (reviewer.TryGetValue(out var rm) ? $"{Name(rm.Tier)} {Describe(rm)}" : "ERROR " + CliApp.Describe(reviewer.Error)));
            if (rm is { Pricing: null })
            {
                host.Out.WriteLine("  " + PriceNotes.NoPriceFound(rm.Model, rm.ConnectionId));
                if (floorHint(rm) is { } hint)
                    host.Out.WriteLine("  " + hint);
            }
            else if (rm is not null && PriceNotes.UnverifiedFallback(rm, catalog) is { } unverified)
                host.Out.WriteLine("  " + unverified);
        }
        if (cli.Flags.Contains("--test-keys"))
            ok &= await TestKeysAsync(host, config, binder, ct).ConfigureAwait(false);
        host.Out.WriteLine(ok ? "config OK" : "config has problems");
        return ok ? ExitCodes.Done : ExitCodes.Usage;
    }

    /// <summary>
    /// M3-25: one minimal request per connection (the transport may retry a 429, 5xx or failed connection within <see cref="KeyTestTimeout"/>);
    /// prints OK, refused key or unreachable. Never a key.
    /// </summary>
    private static async Task<bool> TestKeysAsync(CliHost host, ModelConfig config, ModelBinder binder, CancellationToken ct)
    {
        host.Out.WriteLine("key test (one short request per connection):");
        var ok = true;
        foreach (var r in await KeyChecks.TestAsync(host.Context, config, binder, KeyTestTimeout, ct).ConfigureAwait(false))
        {
            ok &= r.Status is KeyTestStatus.Ok or KeyTestStatus.NotTested;
            var what = r.Status switch
            {
                KeyTestStatus.Ok => "OK",
                KeyTestStatus.Refused => $"KEY REFUSED ({r.Code}): the provider did not accept the key; set it again with `kodemancer key set {r.ConnectionId}`",
                KeyTestStatus.Unreachable => $"UNREACHABLE ({r.Code}): check the network and the connection's URL",
                KeyTestStatus.NotTested => "not tested: no tier uses this connection",
                _ => $"FAILED ({r.Code})",
            };
            host.Out.WriteLine($"  {r.ConnectionId}{(r.Model is null ? "" : " (" + r.Model + ")")}: {what}");
        }
        return ok;
    }

    private static string Name(Tier tier) => tier.ToString().ToLowerInvariant();

    private static string Describe(ResolvedModel m) =>
        $"{m.ConnectionId}/{m.Model}, lab {m.Lab ?? "unknown"}, effort {m.Effort?.ToString() ?? "default"}, "
        + (m.Entry is null ? "not in catalog (limits and prices unknown)" : m.Pricing is null ? "in catalog, pricing unknown" : "in catalog with prices");

    /// <summary>
    /// M3-27 review round 2 note 1: for a configured model the catalog does not list under a known provider, the
    /// "fetched n min ago; `catalog refresh` to retry" hint while the copy is too young for an automatic fetch.
    /// </summary>
    internal static Func<ResolvedModel, string?> MissingHint(ModelConfig config, ModelCatalog catalog, DateTimeOffset now)
    {
        var missing = CatalogService.Missing(config, catalog);
        var hint = CatalogService.RecentFetchHint(catalog, now);
        return m => hint is not null && missing.Contains((m.ConnectionId, m.Model)) ? hint : null;
    }
}

/// <summary>M3-27 <c>kodemancer catalog refresh</c>: one forced fetch of models.dev; prints the source, date and model count.</summary>
public static class CatalogCommand
{
    public const string AcceptSmallerFlag = "--accept-smaller";

    public static async Task<int> RefreshAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var service = CatalogService.For(host.Context);
        var refreshed = await service.RefreshAsync(ct, acceptSmaller: cli.Flags.Contains(AcceptSmallerFlag)).ConfigureAwait(false);
        var now = host.Time.GetUtcNow();
        if (refreshed.Error == "catalog_suspicious")
        {
            // review round 2 note 2: the person may override, explicitly
            host.Err.WriteLine($"error: the fetched catalog lists far fewer models than the local copy (catalog_suspicious), so the copy is kept; "
                + $"if models.dev really shrank, run `kodemancer catalog refresh {AcceptSmallerFlag}`");
            host.Out.WriteLine($"catalog: {PriceNotes.Describe(refreshed.Catalog.Provenance, now)}, {refreshed.Catalog.Models.Count} models");
            return ExitCodes.ProviderFailed;
        }
        if (refreshed.Error is { } code && code != "catalog_save_failed")
        {
            host.Err.WriteLine($"error: the catalog could not be fetched ({code}); still using {PriceNotes.Describe(refreshed.Catalog.Provenance, now)}");
            host.Out.WriteLine($"catalog: {PriceNotes.Describe(refreshed.Catalog.Provenance, now)}, {refreshed.Catalog.Models.Count} models");
            return ExitCodes.ProviderFailed;
        }
        if (refreshed.Error is { } saveCode)
            host.Err.WriteLine($"warning: the fresh catalog is in use but could not be saved ({saveCode}); the next command fetches it again");
        host.Out.WriteLine($"catalog: {PriceNotes.Describe(refreshed.Catalog.Provenance, now)}, {refreshed.Catalog.Models.Count} models");
        if (service.CopyPath is { } path)
            host.Out.WriteLine("local copy: " + path);
        return ExitCodes.Done;
    }
}
