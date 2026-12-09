using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>
/// Parses a non-streaming Chat Completions body (PRV-029, PRV-012) and holds the pieces shared with
/// the stream accumulator, so both paths build the response the same way (PRV-001).
/// </summary>
public static class ChatResponseReader
{
    public static Result<ModelResponse, ProviderError> Parse(ReadOnlySpan<byte> body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body.ToArray());
        }
        catch (JsonException)
        {
            return new ProviderError.BadResponse(BadResponseKind.InvalidJson); // No remote text (PRV-054).
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ProviderError.BadResponse(BadResponseKind.InvalidJson);
            }
            if (BodyError(root) is { } error)
            {
                return error; // PRV-012: an error inside a 200 body is an error.
            }
            var usage = root.TryGetProperty("usage", out var u) ? ParseUsage(u) : null;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            {
                return new ProviderError.BadResponse(BadResponseKind.Empty); // PRV-029: no choice means empty.
            }
            var choice = choices[0];
            var finish = Text(choice, "finish_reason");
            var text = string.Empty;
            var calls = new List<ToolCallPart>();
            if (choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                text = ContentText(message);
                if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var call in toolCalls.EnumerateArray())
                    {
                        calls.Add(ParseToolCall(call));
                    }
                }
            }
            return Assemble(text, calls, finish, usage);
        }
    }

    /// <summary>
    /// The canonical response from the assembled pieces (PRV-001, PRV-002). No text and no tool call
    /// is <c>empty</c> (PRV-011). Reasoning text is not part of the message (see the M1-08 decision).
    /// </summary>
    public static Result<ModelResponse, ProviderError> Assemble(string text, IReadOnlyList<ToolCallPart> calls, string? finish, Usage? usage)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(calls);
        if (text.Length == 0 && calls.Count == 0)
        {
            return new ProviderError.BadResponse(BadResponseKind.Empty);
        }
        var parts = new List<ContentPart>(calls.Count + 1);
        if (text.Length > 0)
        {
            parts.Add(new TextPart(text));
        }
        parts.AddRange(calls);
        var stop = MapFinish(finish, calls.Count > 0);
        return new ModelResponse(new ChatMessage(MessageRole.Assistant, parts), stop, usage);
    }

    /// <summary>
    /// PRV-072: stop/end_turn/stop_sequence/completed → end turn; length/max_tokens/... → max tokens;
    /// tool_calls/tool_use/function_call → tool calls; content_filter → content filter. A missing
    /// reason is tool calls when calls arrived, else end turn; anything else is <see cref="StopReason.Other"/>.
    /// </summary>
    public static StopReason MapFinish(string? finish, bool hasToolCalls) => finish?.ToLowerInvariant() switch
    {
        null or "" => hasToolCalls ? StopReason.ToolCalls : StopReason.EndTurn,
        "stop" or "end_turn" or "stop_sequence" or "completed" => StopReason.EndTurn,
        "length" or "max_tokens" or "max_output_tokens" or "model_context_window_exceeded" => StopReason.MaxTokens,
        "tool_calls" or "tool_use" or "function_call" => StopReason.ToolCalls,
        "content_filter" => StopReason.ContentFilter,
        _ => StopReason.Other,
    };

    /// <summary>
    /// PRV-029, PRV-066: prompt/completion tokens, cached from <c>prompt_tokens_details.cached_tokens</c>
    /// (DeepSeek: <c>prompt_cache_hit_tokens</c>), reasoning from <c>completion_tokens_details.reasoning_tokens</c>
    /// (already inside completion). Values saturate to u32; cache-write is null on Chat. Null when absent.
    /// </summary>
    public static Usage? ParseUsage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var cached = Nested(usage, "prompt_tokens_details", "cached_tokens") ?? Count(usage, "prompt_cache_hit_tokens") ?? 0;
        return new Usage(
            Count(usage, "prompt_tokens") ?? 0,
            Count(usage, "completion_tokens") ?? 0,
            cached,
            Nested(usage, "completion_tokens_details", "reasoning_tokens") ?? 0,
            null);
    }

    /// <summary>PRV-012: the classified error of a non-null <c>error</c> field, with overflow wording mapped (PRV-027).</summary>
    public static ProviderError? BodyError(JsonElement root)
    {
        if (ErrorFields.FromRoot(root) is not { } fields)
        {
            return null;
        }
        return ContextOverflowWording.ForBody(ErrorClassifier.ClassifyBodyError(fields, ConnectionKind.ApiKey), fields);
    }

    /// <summary>PRV-002, PRV-029: arguments may be a string or an object; an object is serialized as JSON text.</summary>
    public static string ArgumentsText(JsonElement arguments) => arguments.ValueKind switch
    {
        JsonValueKind.String => arguments.GetString() ?? string.Empty,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => arguments.GetRawText(),
    };

    /// <summary>A string property, or null when absent or not a string.</summary>
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Malformed arguments stay text: the loop reports them to the model as data, never an exception.
    private static ToolCallPart ParseToolCall(JsonElement call)
    {
        var id = Text(call, "id") ?? string.Empty; // Empty: the loop assigns a synthetic id (LTP-009).
        var name = string.Empty;
        var arguments = string.Empty;
        if (call.ValueKind == JsonValueKind.Object && call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
        {
            name = Text(function, "name") ?? string.Empty;
            arguments = function.TryGetProperty("arguments", out var args) ? ArgumentsText(args) : string.Empty;
        }
        return new ToolCallPart(id, name, arguments);
    }

    // PRV-029: content null is empty text. Some compatible servers send an array of text parts.
    private static string ContentText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
        {
            return string.Empty;
        }
        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Concat(content.EnumerateArray().Select(p => Text(p, "text") ?? string.Empty)),
            _ => string.Empty,
        };
    }

    private static uint? Nested(JsonElement element, string parent, string name) =>
        element.TryGetProperty(parent, out var inner) && inner.ValueKind == JsonValueKind.Object ? Count(inner, name) : null;

    private static uint? Count(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }
        if (value.TryGetUInt64(out var whole))
        {
            return (uint)Math.Min(whole, uint.MaxValue);
        }
        return value.TryGetDouble(out var real) && real > 0 ? (uint)Math.Min(real, uint.MaxValue) : 0;
    }
}
