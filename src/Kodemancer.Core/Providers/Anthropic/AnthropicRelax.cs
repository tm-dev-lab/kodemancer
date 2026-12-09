using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Relax;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// The Anthropic 400 relax ladder (PRV-039, PRV-042, PRV-038), in the rulebook's order:
/// <list type="number">
/// <item>a web-search mention steps the tool down: dynamic, basic (remembered per pair), none;</item>
/// <item><c>budget_tokens</c> while on <c>enabled</c> turns thinking off;</item>
/// <item><c>display</c> drops <c>display</c>;</item>
/// <item><c>context</c> relaxes nothing (PRV-027);</item>
/// <item><c>max_tokens</c> reduces once (cited number remembered, else 8192 not remembered);</item>
/// <item><c>thinking</c>/<c>adaptive</c> (not a <c>signature</c> refusal, PRV-040): adaptive goes to <c>enabled</c> with a budget (or off when no budget fits), enabled goes off;</item>
/// <item><c>output_config</c>/<c>effort</c> drops <c>output_config</c>.</item>
/// </list>
/// </summary>
internal static class AnthropicRelax
{
    /// <summary>PRV-042: the basic web search tool, the first step down from the dynamic one.</summary>
    public const string BasicWebSearchType = "web_search_20250305";

    public static bool TryRelax(RelaxLadder ladder, RelaxText body, ModelRequest request, AnthropicThinkingStyle configured, int maxTokens)
    {
        if (SearchType(ladder, request) is { } search && body.Mentions("web_search", "web search"))
        {
            return ladder.TryApply(search == AnthropicRequestWriter.WebSearchType ? RelaxSteps.WebSearch : RelaxSteps.WebSearchOff);
        }
        var style = Style(ladder, configured);
        var thinking = request.Effort is not null && style != AnthropicThinkingStyle.Off;
        if (thinking && style == AnthropicThinkingStyle.Budget && body.Mentions("budget_tokens"))
        {
            return ladder.TryApply(RelaxSteps.ThinkingOff);
        }
        if (thinking && style == AnthropicThinkingStyle.Adaptive && !ladder.Has(RelaxSteps.ThinkingDisplay) && body.Mentions("display"))
        {
            return ladder.TryApply(RelaxSteps.ThinkingDisplay);
        }
        if (body.MentionsContext)
        {
            return false;
        }
        if (body.Mentions("max_tokens"))
        {
            return body.ReducedMaxTokens(maxTokens) is { } reduced && ladder.TryReduceMaxTokens(reduced.Value, reduced.Remember);
        }
        // PRV-040: a refused signature is about a replayed thinking block, not the optional thinking field.
        if (thinking && body.Mentions("thinking", "adaptive") && !body.Mentions("signature"))
        {
            return ladder.TryApply(style == AnthropicThinkingStyle.Adaptive ? RelaxSteps.Thinking : RelaxSteps.ThinkingOff);
        }
        if (request.Effort is not null && !ladder.Has(RelaxSteps.Effort) && body.Mentions("output_config", "effort"))
        {
            return ladder.TryApply(RelaxSteps.Effort);
        }
        return false;
    }

    /// <summary>The thinking style in force: the configured one stepped down by the ladder.</summary>
    public static AnthropicThinkingStyle Style(RelaxLadder ladder, AnthropicThinkingStyle configured)
    {
        if (ladder.Has(RelaxSteps.ThinkingOff))
        {
            return AnthropicThinkingStyle.Off;
        }
        return ladder.Has(RelaxSteps.Thinking) && configured == AnthropicThinkingStyle.Adaptive ? AnthropicThinkingStyle.Budget : configured;
    }

    /// <summary>PRV-042: the web search type to declare, or null when none is requested or the ladder reached none.</summary>
    public static string? SearchType(RelaxLadder ladder, ModelRequest request)
    {
        if (!request.WebSearch || request.WebSearchMaxUses is 0 || ladder.Has(RelaxSteps.WebSearchOff))
        {
            return null;
        }
        return ladder.Has(RelaxSteps.WebSearch) ? BasicWebSearchType : AnthropicRequestWriter.WebSearchType;
    }

    /// <summary>PRV-039 <c>fallback_used</c> (effort asked, thinking ended off) and PRV-042 <c>web_search_rejected</c>.</summary>
    public static ModelResponse Mark(RelaxLadder ladder, ModelRequest original, AnthropicThinkingStyle configured, int maxTokens, ModelResponse response)
    {
        var style = Style(ladder, configured);
        var off = style == AnthropicThinkingStyle.Off
            || (style == AnthropicThinkingStyle.Budget && original.Effort is { } effort && AnthropicRequestWriter.Budget(effort, maxTokens) is null);
        return response with
        {
            FallbackUsed = response.FallbackUsed || (original.Effort is not null && off && (ladder.Has(RelaxSteps.Thinking) || ladder.Has(RelaxSteps.ThinkingOff))),
            WebSearchRejected = response.WebSearchRejected || (original.WebSearch && ladder.Has(RelaxSteps.WebSearchOff)),
        };
    }
}
