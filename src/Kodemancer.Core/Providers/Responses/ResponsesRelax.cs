using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// The Responses relax ladder (PRV-025, PRV-026), in the streaming order: <c>prompt_cache_key</c>, the
/// <c>web_search</c> tool, <c>reasoning.summary</c> (body mentions <c>summary</c>), the
/// <c>include</c> of encrypted reasoning (body mentions <c>include</c> or <c>encrypted_content</c>; M1-09
/// deferred it here), <c>stream</c> itself (plain JSON reply accepted), then the effort (body mentions
/// <c>effort</c>; drops the whole <c>reasoning</c> object and its include). A body mentioning context
/// never relaxes (PRV-027).
/// </summary>
internal static class ResponsesRelax
{
    public static bool TryRelax(RelaxLadder ladder, RelaxText body, ModelRequest request, bool stream)
    {
        if (body.MentionsContext)
        {
            return false;
        }
        var relaxed = Apply(ladder, request);
        if (!string.IsNullOrEmpty(relaxed.CacheKey) && body.Mentions("prompt_cache_key"))
        {
            return ladder.TryApply(RelaxSteps.CacheKey);
        }
        if (relaxed.WebSearch && MentionsWebSearch(body))
        {
            return ladder.TryApply(RelaxSteps.WebSearch);
        }
        var reasoning = relaxed.Effort is not null;
        if (reasoning && Streaming(ladder, stream) && !ladder.Has(RelaxSteps.ReasoningSummary) && body.Mentions("summary"))
        {
            return ladder.TryApply(RelaxSteps.ReasoningSummary);
        }
        if (reasoning && !ladder.Has(RelaxSteps.ReasoningInclude) && body.Mentions("include", "encrypted_content"))
        {
            return ladder.TryApply(RelaxSteps.ReasoningInclude);
        }
        if (Streaming(ladder, stream) && body.Mentions("stream"))
        {
            return ladder.TryApply(RelaxSteps.Stream);
        }
        if (reasoning && body.Mentions("effort"))
        {
            return ladder.TryApply(RelaxSteps.Effort);
        }
        return false;
    }

    /// <summary>PRV-025 web search match: <c>web_search</c>, or <c>tool</c> with (not) supported, and not effort.</summary>
    public static bool MentionsWebSearch(RelaxText body) =>
        body.Mentions("web_search")
        || (body.Mentions("tool") && body.Mentions("not supported", "unsupported") && !body.Mentions("effort"));

    public static bool Streaming(RelaxLadder ladder, bool stream) => stream && !ladder.Has(RelaxSteps.Stream);

    /// <summary>The request without the dropped cache key, search and effort.</summary>
    public static ModelRequest Apply(RelaxLadder ladder, ModelRequest request)
    {
        var relaxed = request;
        if (ladder.Has(RelaxSteps.CacheKey) && relaxed.CacheKey is not null)
        {
            relaxed = relaxed with { CacheKey = null };
        }
        if (ladder.Has(RelaxSteps.WebSearch) && relaxed.WebSearch)
        {
            relaxed = relaxed with { WebSearch = false };
        }
        if (ladder.Has(RelaxSteps.Effort) && relaxed.Effort is not null)
        {
            relaxed = relaxed with { Effort = null };
        }
        return relaxed;
    }

    /// <summary>PRV-025: <c>fallback_used</c> and <c>web_search_rejected</c> on the response.</summary>
    public static ModelResponse Mark(RelaxLadder ladder, ModelRequest original, ModelResponse response) => response with
    {
        FallbackUsed = response.FallbackUsed || (original.Effort is not null && ladder.Has(RelaxSteps.Effort)),
        WebSearchRejected = response.WebSearchRejected || (original.WebSearch && ladder.Has(RelaxSteps.WebSearch)),
    };
}
