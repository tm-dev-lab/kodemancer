using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>
/// The Chat relax ladder (PRV-025, PRV-026). Streaming order: <c>stream_options</c>, then <c>stream</c>
/// itself (the call falls back to a plain request whose JSON reply is accepted), then
/// <c>reasoning_effort</c>. <c>web_search</c> and <c>prompt_cache_key</c> are never sent on Chat (PRV-028),
/// so they have no step. A body mentioning context never relaxes (PRV-027).
/// </summary>
internal static class ChatRelax
{
    /// <summary>Applies the first step the 400 body names; false when nothing relaxable is named.</summary>
    public static bool TryRelax(RelaxLadder ladder, RelaxText body, ModelRequest request, bool stream)
    {
        if (body.MentionsContext)
        {
            return false;
        }
        if (stream && !ladder.Has(RelaxSteps.Stream))
        {
            if (body.Mentions("stream_options") && !ladder.Has(RelaxSteps.StreamUsage))
            {
                return ladder.TryApply(RelaxSteps.StreamUsage);
            }
            if (body.Mentions("stream") && !body.Mentions("stream_options"))
            {
                return ladder.TryApply(RelaxSteps.Stream);
            }
        }
        if (request.Effort is not null && body.Mentions("reasoning_effort"))
        {
            return ladder.TryApply(RelaxSteps.Effort);
        }
        return false;
    }

    /// <summary>The request as relaxed: without effort once <c>effort</c> applied.</summary>
    public static ModelRequest Apply(RelaxLadder ladder, ModelRequest request) =>
        ladder.Has(RelaxSteps.Effort) && request.Effort is not null ? request with { Effort = null } : request;

    /// <summary>PRV-025: <c>fallback_used</c> when the requested effort was dropped.</summary>
    public static ModelResponse Mark(RelaxLadder ladder, ModelRequest original, ModelResponse response) =>
        original.Effort is not null && ladder.Has(RelaxSteps.Effort) ? response with { FallbackUsed = true } : response;
}
