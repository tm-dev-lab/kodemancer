using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents.Context;

/// <summary>A compacted copy of the history.</summary>
/// <param name="History">The new history (same length and order).</param>
/// <param name="FirstChanged">Index of the first message that changed.</param>
/// <param name="RemovedBytes">Bytes removed (LTP-022 measure).</param>
/// <param name="Items">Results compacted.</param>
public sealed record CompactionPlan(IReadOnlyList<ChatMessage> History, int FirstChanged, long RemovedBytes, int Items);

/// <summary>
/// LTP-023/LTP-024 step-wise micro-compaction. Pure: works on a copy and reports what changed, so
/// the loop can price it first (LTP-026). Eligible: tool results the model has seen, outside the
/// most recent <see cref="ContextPolicy.KeepRecentPerTool"/> per tool name. Large results become an
/// index note (LTP-025); large string arguments of successful calls become an omission marker.
/// Never touched: the unseen batch after the last assistant message, failed calls' arguments,
/// existing notes, the head (system messages and briefing), message order, messages with images.
/// </summary>
public static class MicroCompactor
{
    /// <summary>
    /// Compacts oldest-first until <paramref name="estimate"/> of the remaining bytes reaches
    /// <paramref name="targetTokens"/>. <paramref name="keepRecent"/> overrides the per-tool keep
    /// (0 compacts every seen result, used to pre-compact a summary input, LTP-038). Null when nothing changed.
    /// </summary>
    public static CompactionPlan? Compact(
        IReadOnlyList<ChatMessage> history, ContextPolicy policy, Func<long, long> estimate, long targetTokens, int? keepRecent = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(estimate);
        var work = history.ToList();
        var head = PromptCacheKey.HeadCount(work);
        var lastAssistant = work.FindLastIndex(m => m.Role == MessageRole.Assistant);
        if (lastAssistant < 0)
        {
            return null;
        }
        var calls = IndexCalls(work);
        var seen = new List<(int Index, ToolResultPart Result, string? Tool)>();
        for (var i = head; i < lastAssistant; i++)
        {
            if (work[i].Role == MessageRole.Tool && work[i].Parts is [ToolResultPart r])
            {
                seen.Add((i, r, calls.TryGetValue(r.CallId, out var c) ? c.Call.Name : null));
            }
        }
        var keep = keepRecent ?? policy.KeepRecentPerTool;
        var kept = seen.GroupBy(s => s.Tool ?? "")
            .SelectMany(g => g.OrderByDescending(s => s.Index).Take(keep))
            .Select(s => s.Index)
            .ToHashSet();
        var bytes = HistoryBytes.Of(work);
        var startBytes = bytes;
        var first = int.MaxValue;
        var items = 0;
        foreach (var (index, result, tool) in seen.Where(s => !kept.Contains(s.Index)))
        {
            if (estimate(bytes) <= targetTokens)
            {
                break;
            }
            var changed = false;
            var call = calls.GetValueOrDefault(result.CallId);
            var isNote = CompactionNote.IsNote(result.Content);
            // LTP-024: arguments of failed calls stay; an existing note hides the outcome, so keep them too.
            if (call.Call is not null && !isNote && !CompactionNote.IsFailure(result.Content) && !HasImages(work[call.Index]))
            {
                var args = OmitLargeStrings(call.Call.ArgumentsJson, policy.LargeItemBytes);
                if (args is not null)
                {
                    var before = HistoryBytes.Of(work[call.Index]);
                    work[call.Index] = Replace(work[call.Index], call.Call, call.Call with { ArgumentsJson = args });
                    bytes += HistoryBytes.Of(work[call.Index]) - before;
                    first = Math.Min(first, call.Index);
                    calls[result.CallId] = (call.Index, call.Call with { ArgumentsJson = args });
                    changed = true;
                }
            }
            if (!isNote && HistoryBytes.Of(result.Content) > policy.LargeItemBytes)
            {
                var note = CompactionNote.For(tool, call.Call?.ArgumentsJson, result.Content);
                bytes += HistoryBytes.Of(note) - HistoryBytes.Of(result.Content);
                work[index] = new ChatMessage(MessageRole.Tool, [result with { Content = note }]);
                first = Math.Min(first, index);
                changed = true;
            }
            items += changed ? 1 : 0;
        }
        return first == int.MaxValue ? null : new CompactionPlan(work, first, startBytes - bytes, items);
    }

    /// <summary>Call id to the assistant message index and the call (the latest call wins on a reused id).</summary>
    private static Dictionary<string, (int Index, ToolCallPart Call)> IndexCalls(List<ChatMessage> history)
    {
        var map = new Dictionary<string, (int, ToolCallPart)>(StringComparer.Ordinal);
        for (var i = 0; i < history.Count; i++)
        {
            foreach (var call in history[i].ToolCalls)
            {
                map[call.Id] = (i, call);
            }
        }
        return map;
    }

    private static bool HasImages(ChatMessage m) => m.Parts.Any(p => p is ImagePart);

    private static ChatMessage Replace(ChatMessage message, ContentPart old, ContentPart replacement) =>
        message with { Parts = message.Parts.Select(p => ReferenceEquals(p, old) || p == old ? replacement : p).ToList() };

    /// <summary>LTP-023: string values over the limit, at any depth, become the omission marker; null when none. Result stays valid JSON.</summary>
    internal static string? OmitLargeStrings(string argumentsJson, int limitBytes)
    {
        try
        {
            var root = JsonNode.Parse(argumentsJson);
            return root is not null && Walk(root, limitBytes) ? root.ToJsonString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null; // not JSON, or a lone surrogate: leave the arguments as they are
        }
    }

    private static bool Walk(JsonNode node, int limit)
    {
        var changed = false;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && HistoryBytes.Of(s) > limit)
                    {
                        obj[key] = CompactionNote.OmittedValue(s);
                        changed = true;
                    }
                    else if (child is not null)
                    {
                        changed |= Walk(child, limit);
                    }
                }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s) && HistoryBytes.Of(s) > limit)
                    {
                        arr[i] = CompactionNote.OmittedValue(s);
                        changed = true;
                    }
                    else if (arr[i] is { } child)
                    {
                        changed |= Walk(child, limit);
                    }
                }
                break;
        }
        return changed;
    }
}
