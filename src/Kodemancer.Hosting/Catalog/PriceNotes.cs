using System.Globalization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Catalog;

/// <summary>
/// M3-27 (owner, 2026-12-10): a model with no price found counts as $0, and that is said plainly wherever spend shows,
/// with the stable code <see cref="Code"/>; never a silent $0. With a spending limit the refusal stays
/// (<c>pricing_unknown</c>, <c>autonomy_needs_priced_model</c>).
/// </summary>
public static class PriceNotes
{
    public const string Code = "price_unknown";

    /// <summary>The one sentence every surface uses.</summary>
    public static string NoPriceFound(string model, string connection) =>
        $"{Code}: No price found for {model} on {connection}; spend shows as $0";

    /// <summary>M3-27 review F-03: the code of a bound model priced from the unverified snapshot fallback.</summary>
    public const string UnverifiedCode = "price_unverified";

    /// <summary>The sentence for a model models.dev no longer lists, kept from the hand-written, unverified snapshot.</summary>
    public static string UnverifiedFallback(string model, string connection) =>
        $"{UnverifiedCode}: {model} on {connection} is no longer listed by models.dev; its limits and prices come from the "
        + "embedded snapshot, which is unverified, so spend and --max-usd are approximate";

    /// <summary>
    /// The <see cref="UnverifiedFallback"/> sentence when <paramref name="model"/>'s catalog entry is a snapshot fallback whose
    /// snapshot is unverified; null otherwise (a live entry, or a catalog that is itself the snapshot: that one is warned
    /// about as a whole).
    /// </summary>
    public static string? UnverifiedFallback(ResolvedModel model, ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(catalog);
        return model.Entry is { } entry && catalog.IsFallback(entry) && catalog.IsUnverified(entry)
            ? UnverifiedFallback(model.Model, model.ConnectionId) : null;
    }

    /// <summary>The catalog's source and age for one line, e.g. <c>models.dev (url), fetched 2026-12-10 08:00Z (3 h ago)</c>.</summary>
    public static string Describe(CatalogProvenance provenance, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        if (provenance.FetchedAt is not { } at)
        {
            return provenance.Label + " (never fetched; the offline fallback)";
        }
        var age = now - at;
        var ago = age.TotalHours >= 48 ? $"{(int)age.TotalDays} days ago" : age.TotalMinutes >= 90 ? $"{(int)age.TotalHours} h ago" : $"{Math.Max(0, (int)age.TotalMinutes)} min ago";
        return $"{provenance.Label}, fetched {at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}Z ({ago})";
    }

    /// <summary>The price record of a resolved model under <paramref name="catalog"/>.</summary>
    public static PriceRecord Record(ResolvedModel model, ModelCatalog catalog, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(catalog);
        if (model.Pricing is null || model.Entry is not { } entry)
            return new PriceRecord(now, model.ConnectionId, model.Model, false, "no price found", null);
        var source = catalog.IsFallback(entry) ? CatalogProvenance.EmbeddedSnapshot : catalog.Provenance;
        return new PriceRecord(now, model.ConnectionId, model.Model, true, source.Label, source.FetchedAt);
    }

    /// <summary>
    /// Records, in the spec's price log, the price source of every model a run of <paramref name="tasks"/> may call (the
    /// planner, each reachable executor tier and its reviewer), so the receipts can state it. A write failure is not fatal.
    /// </summary>
    public static void RecordRun(ModelBinder binder, ModelCatalog catalog, IReadOnlyList<TaskDocument> tasks, DeliveryPaths paths, string specId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(binder);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(paths);
        var models = new List<Result<ResolvedModel, BindingError>> { binder.Resolve(ModelConfig.DefaultTier(AgentFunction.Plan)) };
        for (var t = tasks.Count == 0 ? TaskTier.Complex + 1 : tasks.Min(x => x.Tier); t <= TaskTier.Complex; t++)
            models.AddRange([binder.Resolve(TierPolicy.ModelTier(t)), binder.Resolver.ResolveReviewer(TierPolicy.ModelTier(t))]);
        foreach (var m in models.Where(m => m.IsSuccess).Select(m => m.Value).DistinctBy(m => (m.ConnectionId, m.Model)))
            _ = PriceLog.Append(paths.PriceFile(specId), Record(m, catalog, now)); // best effort: the receipt then lists fewer sources
    }
}
