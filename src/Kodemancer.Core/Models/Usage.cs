namespace Kodemancer.Core.Models;

/// <summary>
/// Normalized token usage (PRV-066): prompt includes cache reads and writes; completion includes
/// reasoning; cached and cache-write are subsets of prompt; reasoning is a subset of completion.
/// Cache-write is null when the provider does not report it (only Anthropic does, PRV-046).
/// Sums saturate at <see cref="uint.MaxValue"/>.
/// </summary>
public sealed record Usage(uint PromptTokens, uint CompletionTokens, uint CachedTokens, uint ReasoningTokens, uint? CacheWriteTokens)
{
    public static Usage Zero { get; } = new(0, 0, 0, 0, null);

    public static Usage operator +(Usage left, Usage right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        uint? cacheWrite = left.CacheWriteTokens is null && right.CacheWriteTokens is null
            ? null
            : Sat(left.CacheWriteTokens ?? 0, right.CacheWriteTokens ?? 0);
        return new(
            Sat(left.PromptTokens, right.PromptTokens),
            Sat(left.CompletionTokens, right.CompletionTokens),
            Sat(left.CachedTokens, right.CachedTokens),
            Sat(left.ReasoningTokens, right.ReasoningTokens),
            cacheWrite);
    }

    public static Usage Add(Usage left, Usage right) => left + right;

    private static uint Sat(uint a, uint b) => (uint)Math.Min((ulong)a + b, uint.MaxValue);
}

/// <summary>A cost in US dollars, exact decimal arithmetic.</summary>
public readonly record struct UsdCost(decimal Amount)
{
    public static UsdCost Zero => default;

    public static UsdCost operator +(UsdCost left, UsdCost right) => new(left.Amount + right.Amount);

    public static UsdCost Add(UsdCost left, UsdCost right) => left + right;
}
