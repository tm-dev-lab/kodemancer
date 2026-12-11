using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Board;

/// <summary>M3-09 (M3-27's rule): a model the run bound without a price; its spend counts and shows as $0.</summary>
public sealed record UnpricedModel(string Connection, string Model);

/// <summary>
/// M3-09: the lane's spend figures from one <see cref="SpendSummary"/>, so the live tail and the full read draw the same
/// numbers: the total against the cap, tokens per model (ordered by model name), each card's spend, the unreadable lines
/// and the models with no price. The live totals replace the read's, never add to them.
/// </summary>
public static class SpendOverlay
{
    /// <summary>The lane with <paramref name="spend"/>'s figures; the cap and the run's own cap stay as read.</summary>
    public static LaneView Apply(LaneView lane, SpendSummary spend, IReadOnlyList<UnpricedModel> unpriced)
    {
        ArgumentNullException.ThrowIfNull(lane);
        ArgumentNullException.ThrowIfNull(spend);
        ArgumentNullException.ThrowIfNull(unpriced);
        var cap = lane.Spend.CapUsd;
        var view = lane.Spend with
        {
            Usd = spend.Spec.Usd,
            Fraction = cap is > 0m ? (double)(spend.Spec.Usd / cap.Value) : null,
            Tokens = spend.Spec.InputTokens + spend.Spec.OutputTokens,
            SkippedLines = spend.SkippedLines,
        };
        return lane with
        {
            Spend = view,
            TokensPerModel = Tokens(spend),
            Cards = lane.Cards.Select(c => c with { Usd = spend.ForTask(c.TaskId).Usd }).ToList(),
            Unpriced = unpriced,
        };
    }

    /// <summary>Tokens and dollars per model, ordered by model name.</summary>
    public static IReadOnlyList<ModelTokens> Tokens(SpendSummary spend)
    {
        ArgumentNullException.ThrowIfNull(spend);
        return spend.PerModel.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => new ModelTokens(m.Key, m.Value.InputTokens + m.Value.OutputTokens, m.Value.Usd)).ToList();
    }

    /// <summary>
    /// The (connection, model) pairs of <paramref name="spent"/> whose latest price record says no price was found (M3-27): a
    /// model priced later is priced; a pair with no record at all is not named (its source is unknown, not missing); a
    /// connection that never spent on the model is not named, even if a run bound it there.
    /// </summary>
    public static IReadOnlyList<UnpricedModel> Unpriced(IReadOnlyList<PriceRecord> records, IEnumerable<(string Connection, string Model)> spent)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(spent);
        var wanted = spent.ToHashSet();
        return records.Where(r => wanted.Contains((r.Connection, r.Model)))
            .GroupBy(r => (r.Model, r.Connection))
            .Select(g => g.MaxBy(r => r.RecordedAt)!)
            .Where(r => !r.Priced)
            .OrderBy(r => r.Model, StringComparer.Ordinal).ThenBy(r => r.Connection, StringComparer.Ordinal)
            .Select(r => new UnpricedModel(r.Connection, r.Model)).ToList();
    }
}
