using System.Buffers;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// The input items an assistant turn is resent as (PRV-033). Its stored output items go back
/// verbatim, except where the canonical message says otherwise:
/// <list type="bullet">
/// <item>a <c>function_call</c> whose <c>call_id</c> or arguments differ from the message's tool call at
/// the same position is rewritten with the message's values (PRV-058 synthetic ids filled by the loop,
/// PRV-059 arguments rewritten by compaction);</item>
/// <item>a reasoning item without <c>encrypted_content</c> is dropped (it cannot be resolved with
/// <c>store:false</c>), and so is a reasoning item with no output item after it; when any reasoning
/// of the turn is dropped, its message and function_call items go without their <c>id</c>, which the
/// server binds to the missing reasoning item (review round 1, F-01);</item>
/// <item><c>web_search_call</c> items are never resent.</item>
/// </list>
/// When the stored items no longer describe the message (none stored, e.g. reasoning released after a
/// prefix change, LTP-027; a different number or order of calls; a different text), the turn is
/// rebuilt from the message alone: an assistant text item when there is text or no call, then one
/// <c>function_call</c> per call. Stored reasoning is dropped with them, so no reasoning item is ever
/// resent without the output it produced.
/// </summary>
internal static class ResponsesReplay
{
    /// <summary>Raw JSON input items for <paramref name="assistant"/>, or a static config error.</summary>
    public static Result<IReadOnlyList<string>, ProviderError> Items(ChatMessage assistant)
    {
        var calls = assistant.ToolCalls;
        // LTP-009/PRV-058: the loop fills missing ids before the call is stored; an id still missing
        // here would orphan its result, so it fails locally before sending.
        if (calls.Any(c => ToolCallIds.IsMissing(c.Id)))
        {
            return new ProviderError.InvalidConfig("tool_call_without_id");
        }
        var stored = assistant.ProviderItems.Where(p => p.Family == ProtocolFamily.OpenAIResponses).ToArray();
        if (stored.Length > 0 && Replay(stored, assistant.Text, calls) is { } replayed)
        {
            return Result.Ok<IReadOnlyList<string>, ProviderError>(replayed);
        }
        return Result.Ok<IReadOnlyList<string>, ProviderError>(Rebuild(assistant.Text, calls));
    }

    /// <summary>The stored items, mirrored and pruned; null when they do not match the message.</summary>
    private static List<string>? Replay(OpaqueProviderItem[] stored, string text, IReadOnlyList<ToolCallPart> calls)
    {
        var items = new List<(string Raw, ItemKind Kind)>(stored.Length);
        var storedText = string.Empty;
        var callIndex = 0;
        var droppedReasoning = false;
        foreach (var item in stored)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(item.RawJson);
            }
            catch (JsonException)
            {
                return null; // Not resendable as an item; rebuild from the message.
            }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }
                switch (ResponsesItems.Type(root))
                {
                    case ResponsesItems.WebSearchCall:
                        break;
                    case ResponsesItems.Reasoning:
                        if (ResponsesItems.IsResendableReasoning(root))
                        {
                            items.Add((item.RawJson, ItemKind.Reasoning));
                        }
                        else
                        {
                            droppedReasoning = true;
                        }
                        break;
                    case ResponsesItems.Message:
                        storedText = ResponsesItems.JoinParagraph(storedText, ResponsesItems.MessageText(root));
                        items.Add((item.RawJson, ItemKind.Linked));
                        break;
                    case ResponsesItems.FunctionCall:
                        if (callIndex >= calls.Count || ChatCompletions.ChatResponseReader.Text(root, "name") != calls[callIndex].Name
                            || Mirror(item.RawJson, root, calls[callIndex]) is not { } mirrored)
                        {
                            return null;
                        }
                        items.Add((mirrored, ItemKind.Linked));
                        callIndex++;
                        break;
                    default:
                        items.Add((item.RawJson, ItemKind.Other));
                        break;
                }
            }
        }
        if (callIndex != calls.Count || storedText != text)
        {
            return null;
        }
        // A reasoning item must be followed by the output it produced; trailing ones have none.
        var last = items.FindLastIndex(i => i.Kind != ItemKind.Reasoning);
        droppedReasoning |= last + 1 < items.Count;
        var kept = items.Take(last + 1).ToList();
        return droppedReasoning ? WithoutLinkedIds(kept) : kept.Select(i => i.Raw).ToList();
    }

    /// <summary>
    /// Review round 1, F-01: the server binds <c>fc_</c>/<c>msg_</c> item ids to the reasoning item that
    /// produced them and rejects an id whose reasoning item is missing. When any reasoning of the turn
    /// was dropped, the turn's message and function_call items go without their <c>id</c> (the API does
    /// not require it); null (rebuild the turn) when an item cannot be edited.
    /// </summary>
    private static List<string>? WithoutLinkedIds(List<(string Raw, ItemKind Kind)> items)
    {
        var result = new List<string>(items.Count);
        foreach (var (raw, kind) in items)
        {
            if (kind != ItemKind.Linked)
            {
                result.Add(raw);
            }
            else if (ResponsesItems.WithoutId(raw) is { } bare)
            {
                result.Add(bare);
            }
            else
            {
                return null;
            }
        }
        return result;
    }

    private enum ItemKind
    {
        Reasoning,

        /// <summary>A message or function_call: its id may be bound to the turn's reasoning.</summary>
        Linked,
        Other,
    }

    private static string? Mirror(string raw, JsonElement item, ToolCallPart call) =>
        ResponsesItems.CallId(item) == call.Id && ResponsesItems.Arguments(item) == call.ArgumentsJson
            && !ResponsesItems.ArgumentsNeedNormalizing(item)
            ? raw
            : ResponsesItems.WithCall(raw, call.Id, call.ArgumentsJson);

    /// <summary>PRV-033: rebuilt items when no stored item describes the turn.</summary>
    private static List<string> Rebuild(string text, IReadOnlyList<ToolCallPart> calls)
    {
        var items = new List<string>(calls.Count + 1);
        if (text.Length > 0 || calls.Count == 0)
        {
            items.Add(Json(w =>
            {
                w.WriteString("role", "assistant");
                w.WriteString("content", text);
            }));
        }
        foreach (var call in calls)
        {
            items.Add(Json(w =>
            {
                w.WriteString("type", ResponsesItems.FunctionCall);
                w.WriteString("call_id", call.Id);
                w.WriteString("name", call.Name);
                w.WriteString("arguments", call.ArgumentsJson);
            }));
        }
        return items;
    }

    private static string Json(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            body(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
