using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// The Gemini 400 relax ladder (PRV-049), in order: a body mentioning <c>google_search</c>, "google search"
/// or <c>grounding</c> drops search; <c>thinking_summaries</c> drops the summaries; <c>context</c> relaxes
/// nothing (PRV-027); <c>max_output_tokens</c> reduces once with the PRV-038 number logic (a cited value is
/// remembered); <c>thinking</c> drops <c>thinking_level</c> and the summaries. Each step at most once per call.
/// </summary>
internal static class GeminiRelax
{
    public static bool TryRelax(RelaxLadder ladder, RelaxText body, ModelRequest request, int? maxOutputTokens)
    {
        var relaxed = Apply(ladder, request);
        if (relaxed.WebSearch && relaxed.WebSearchMaxUses is not 0 && body.Mentions("google_search", "google search", "grounding"))
        {
            return ladder.TryApply(RelaxSteps.WebSearch);
        }
        var thinking = request.Effort is not null && !ladder.Has(RelaxSteps.Thinking);
        if (thinking && !ladder.Has(RelaxSteps.ThinkingSummary) && body.Mentions("thinking_summaries", "thinking summaries"))
        {
            return ladder.TryApply(RelaxSteps.ThinkingSummary);
        }
        if (body.MentionsContext)
        {
            return false;
        }
        if (body.Mentions("max_output_tokens"))
        {
            var current = maxOutputTokens ?? GeminiConnection.AssumedOutputLimit;
            return body.ReducedMaxTokens(current) is { } reduced && ladder.TryReduceMaxTokens(reduced.Value, reduced.Remember);
        }
        if (thinking && body.Mentions("thinking"))
        {
            return ladder.TryApply(RelaxSteps.Thinking);
        }
        return false;
    }

    /// <summary>The request without the dropped search.</summary>
    public static ModelRequest Apply(RelaxLadder ladder, ModelRequest request) =>
        ladder.Has(RelaxSteps.WebSearch) && request.WebSearch ? request with { WebSearch = false, WebSearchMaxUses = null } : request;

    /// <summary>PRV-025: effort asked and the thinking level dropped; search asked and dropped.</summary>
    public static ModelResponse Mark(RelaxLadder ladder, ModelRequest original, ModelResponse response) => response with
    {
        FallbackUsed = response.FallbackUsed || (original.Effort is not null && ladder.Has(RelaxSteps.Thinking)),
        WebSearchRejected = response.WebSearchRejected || (original.WebSearch && ladder.Has(RelaxSteps.WebSearch)),
    };
}
