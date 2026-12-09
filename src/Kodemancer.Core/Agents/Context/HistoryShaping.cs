using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents.Context;

/// <summary>
/// LTP-027: after history changes at <c>first</c>, later assistant turns drop their provider-signed
/// reasoning (opaque items), which is bound to the old prefix. The current turn with pending tool
/// calls (the last assistant message, with calls) is held: the API needs its reasoning while the tool
/// loop continues; the loop releases it once a newer assistant turn exists.
/// </summary>
public static class ReasoningRelease
{
    /// <summary>Strips opaque items after <paramref name="first"/>; returns the held message index, if any.</summary>
    public static int? Apply(List<ChatMessage> history, int first)
    {
        ArgumentNullException.ThrowIfNull(history);
        var last = history.FindLastIndex(m => m.Role == MessageRole.Assistant);
        int? held = null;
        for (var i = Math.Max(0, first); i < history.Count; i++)
        {
            var m = history[i];
            if (m.Role != MessageRole.Assistant || m.ProviderItems.Count == 0)
            {
                continue;
            }
            if (i == last && m.ToolCalls.Count > 0)
            {
                held = i;
                continue;
            }
            history[i] = Strip(m);
        }
        return held;
    }

    public static ChatMessage Strip(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message with { Parts = message.Parts.Where(p => p is not OpaqueProviderItem).ToList() };
    }
}

/// <summary>
/// LTP-026: compaction is applied only when it pays: <c>R·p_read·H ≥ I·(p_write − p_read)</c>,
/// R tokens removed, I tokens from the first changed message to the end, H the horizon. With a cold
/// cache any R &gt; 0 pays.
/// </summary>
public static class CompactionCost
{
    public static bool Pays(long removed, long invalidated, long horizon, CachePrices prices, bool coldCache)
    {
        ArgumentNullException.ThrowIfNull(prices);
        if (removed <= 0)
        {
            return false;
        }
        return coldCache || removed * prices.CacheReadPerMTok * horizon >= invalidated * (prices.CacheWritePerMTok - prices.CacheReadPerMTok);
    }

    /// <summary>H = min(steps remaining, calls made (at least 1), calls until the summary threshold at the measured growth).</summary>
    public static long Horizon(int stepsRemaining, int callsMade, long estimate, long summaryThreshold, double? growthPerCall)
    {
        long h = Math.Min(Math.Max(0, stepsRemaining), Math.Max(1, callsMade));
        if (growthPerCall is > 0 and var g)
        {
            h = Math.Min(h, (long)Math.Ceiling(Math.Max(0, summaryThreshold - estimate) / g));
        }
        return h;
    }
}

/// <summary>
/// LTP-028 count-based trim, the last defense: above the limit, keep the head (system messages and
/// briefing), one truncation note, then the most recent messages, with the cut moved past leading
/// tool results so none is orphaned. A previous truncation note is not repeated.
/// </summary>
public static class HistoryTrimmer
{
    public static (List<ChatMessage> History, int Dropped)? Trim(IReadOnlyList<ChatMessage> history, ContextPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(policy);
        if (history.Count <= policy.TrimAboveMessages)
        {
            return null;
        }
        var head = PromptCacheKey.HeadCount(history);
        var cut = Math.Max(head, history.Count - policy.TrimKeepMessages);
        while (cut < history.Count && (history[cut].Role == MessageRole.Tool || IsTrimNote(history[cut])))
        {
            cut++;
        }
        var result = history.Take(head).ToList();
        result.Add(ChatMessage.User(LoopMessages.TrimNote));
        result.AddRange(history.Skip(cut).Where(m => !IsTrimNote(m)));
        return (result, history.Count + 1 - result.Count);
    }

    /// <summary>A truncation note of this or an earlier session.</summary>
    public static bool IsTrimNote(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Role == MessageRole.User && message.Text == LoopMessages.TrimNote;
    }
}
