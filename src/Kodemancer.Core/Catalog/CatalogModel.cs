using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Catalog;

/// <summary>
/// Prices in USD per million tokens. Input is the uncached input price; cache read and write fall back to
/// the input price when unlisted; reasoning falls back to the output price.
/// </summary>
public sealed record ModelPricing(
    decimal InputPerMTok,
    decimal OutputPerMTok,
    decimal? CacheReadPerMTok = null,
    decimal? CacheWritePerMTok = null,
    decimal? ReasoningPerMTok = null,
    ContextTier? AboveContext = null)
{
    private const decimal Million = 1_000_000m;

    /// <summary>
    /// The cost of one call's usage under PRV-066 semantics: prompt includes cache reads and writes, completion
    /// includes reasoning. Uncached input = prompt - cached - cache write (never below zero).
    /// </summary>
    public UsdCost Price(Usage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        if (AboveContext is { } tier && usage.PromptTokens > tier.ContextTokens)
        {
            return tier.Pricing.Price(usage); // the whole call is billed at the long-context rates
        }
        long prompt = usage.PromptTokens;
        long cached = Math.Min(usage.CachedTokens, prompt);
        long written = Math.Min(usage.CacheWriteTokens ?? 0, prompt - cached);
        long fresh = prompt - cached - written;
        long reasoning = Math.Min(usage.ReasoningTokens, usage.CompletionTokens);
        long output = usage.CompletionTokens - reasoning;
        var total = (fresh * InputPerMTok)
            + (cached * (CacheReadPerMTok ?? InputPerMTok))
            + (written * (CacheWritePerMTok ?? InputPerMTok))
            + (output * OutputPerMTok)
            + (reasoning * (ReasoningPerMTok ?? OutputPerMTok));
        return new UsdCost(total / Million);
    }

    /// <summary>LTP-026 cache prices for compaction economics; null when the catalog lists no cache read price.</summary>
    public CachePrices? CachePrices =>
        CacheReadPerMTok is { } read ? new CachePrices(read, CacheWritePerMTok ?? InputPerMTok) : null;
}

/// <summary>
/// models.dev <c>cost.tiers</c> of type <c>context</c>: a call whose prompt exceeds <paramref name="ContextTokens"/>
/// is priced entirely at <paramref name="Pricing"/> (e.g. Claude Haiku 5.5 above 100k tokens).
/// </summary>
public sealed record ContextTier(long ContextTokens, ModelPricing Pricing);

/// <summary>What a model can take or do (from the catalog; absent flags read as false).</summary>
public sealed record ModelCapabilities(bool Tools, bool Reasoning, bool Images, bool Json);

/// <summary>One catalog entry: limits, prices, capabilities and the wire family of its provider.</summary>
public sealed record CatalogModel(
    string Provider,
    string Id,
    ProtocolFamily Family,
    int? ContextWindow,
    int? MaxOutputTokens,
    ModelPricing? Pricing,
    ModelCapabilities Capabilities)
{
    /// <summary>The canonical lab that made the model (<see cref="ModelLabs"/>), whoever hosts it; null when not listed or unknown.</summary>
    public string? Lab { get; init; }

    /// <summary>M3-22d: the catalog's display name ("Claude Haiku 5.5"); null when it lists none (the app then shows the id).</summary>
    public string? Name { get; init; }
}
