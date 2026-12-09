using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// One parsed Messages reply: the canonical result, whether the server loop paused (<c>pause_turn</c>,
/// PRV-043) and the canonical content blocks (for a continuation).
/// </summary>
internal sealed record AnthropicTurn(Result<ModelResponse, ProviderError> Result, bool Paused, IReadOnlyList<string> Blocks, string? StopReason);

/// <summary>
/// Parses a Messages reply (PRV-041, PRV-012, PRV-040, PRV-044, PRV-046): the non-streaming body and the
/// message a stream assembles, so both build the response the same way (PRV-001, PRV-045).
/// </summary>
public static class AnthropicResponseReader
{
    /// <summary>Parses a non-streaming body. <paramref name="responseJson"/> strips a JSON fence (PRV-041).</summary>
    public static Result<ModelResponse, ProviderError> Parse(ReadOnlySpan<byte> body, bool responseJson = false) =>
        ParseTurn(body, responseJson).Result;

    internal static AnthropicTurn ParseTurn(ReadOnlySpan<byte> body, bool responseJson)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body.ToArray());
        }
        catch (JsonException)
        {
            return Failed(new ProviderError.BadResponse(BadResponseKind.InvalidJson)); // No remote text (PRV-054).
        }
        using (doc)
        {
            return ParseMessage(doc.RootElement, responseJson);
        }
    }

    /// <summary>A message object: <c>content[]</c>, <c>stop_reason</c> and <c>usage</c>.</summary>
    internal static AnthropicTurn ParseMessage(JsonElement message, bool responseJson)
    {
        if (message.ValueKind != JsonValueKind.Object)
        {
            return Failed(new ProviderError.BadResponse(BadResponseKind.InvalidJson));
        }
        if (BodyError(message) is { } error)
        {
            return Failed(error); // PRV-012: type:"error" or an error object is an error.
        }
        var blocks = new List<string>();
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object))
            {
                if (AnthropicBlocks.Type(block) is not null && AnthropicBlocks.Canonical(block) is { } raw)
                {
                    blocks.Add(raw); // PRV-045: a block without a type would be rejected on resend.
                }
            }
        }
        var usageElement = message.TryGetProperty("usage", out var u) ? u : default;
        return FromBlocks(blocks, ChatResponseReader.Text(message, "stop_reason"), ParseUsage(usageElement), SearchCount(usageElement), responseJson);
    }

    /// <summary>
    /// Builds the response from canonical blocks. Text: PRV-041 joining (empty text blocks are dropped, the
    /// API rejects them on resend). Calls: <c>tool_use</c> with its input as JSON text, null input as
    /// <c>"{}"</c>, any other input kept as its JSON text so the loop reports it to the model as data.
    /// Every block is kept verbatim as an opaque part for the next turn (PRV-040). Finish: tool calls, else
    /// max tokens (<c>max_tokens</c>, <c>model_context_window_exceeded</c>, PRV-072), else content filter for a
    /// <c>refusal</c> that still produced output, else end turn. No text and no call is <c>incomplete(refusal)</c>
    /// on a refusal, otherwise <c>empty</c>, except during <c>pause_turn</c> (PRV-041, PRV-043).
    /// </summary>
    internal static AnthropicTurn FromBlocks(IReadOnlyList<string> blocks, string? stopReason, Usage? usage, int searches, bool responseJson)
    {
        var text = string.Empty;
        var calls = new List<ToolCallPart>();
        var items = new List<ContentPart>(blocks.Count);
        var kept = new List<string>(blocks.Count);
        var adjacent = false;
        foreach (var raw in blocks)
        {
            using var doc = JsonDocument.Parse(raw);
            var block = doc.RootElement;
            var type = AnthropicBlocks.Type(block);
            if (type == AnthropicBlocks.Text)
            {
                var piece = ChatResponseReader.Text(block, "text") ?? string.Empty;
                if (piece.Length == 0)
                {
                    continue; // PRV-040: empty text blocks are rejected on resend; they also do not split text.
                }
                text = AnthropicBlocks.JoinText(text, piece, adjacent);
                adjacent = true;
            }
            else
            {
                adjacent = false;
                if (type == AnthropicBlocks.ToolUse)
                {
                    calls.Add(new ToolCallPart(
                        ChatResponseReader.Text(block, "id") ?? string.Empty, // Empty: the loop assigns a synthetic id (LTP-009).
                        ChatResponseReader.Text(block, "name") ?? string.Empty,
                        InputText(block)));
                }
            }
            kept.Add(raw);
            items.Add(new OpaqueProviderItem(ProtocolFamily.AnthropicMessages, raw));
        }
        var paused = stopReason == "pause_turn";
        if (text.Length == 0 && calls.Count == 0 && !paused)
        {
            ProviderError empty = stopReason == "refusal"
                ? new ProviderError.BadResponse(BadResponseKind.Incomplete, ProviderCode.TryCreate("refusal"))
                : new ProviderError.BadResponse(BadResponseKind.Empty);
            return new AnthropicTurn(empty, false, kept, stopReason);
        }
        if (responseJson)
        {
            text = AnthropicBlocks.Unfence(text);
        }
        var parts = new List<ContentPart>(calls.Count + items.Count + 1);
        if (text.Length > 0)
        {
            parts.Add(new TextPart(text));
        }
        parts.AddRange(calls);
        parts.AddRange(items);
        var stop = calls.Count > 0 ? StopReason.ToolCalls : stopReason switch
        {
            "max_tokens" or "model_context_window_exceeded" => StopReason.MaxTokens,
            "refusal" => StopReason.ContentFilter,
            _ => StopReason.EndTurn,
        };
        var response = new ModelResponse(new ChatMessage(MessageRole.Assistant, parts), stop, usage) { WebSearchCalls = searches };
        return new AnthropicTurn(response, paused, kept, stopReason);
    }

    /// <summary>
    /// PRV-046, PRV-066: prompt = <c>input_tokens + cache_read_input_tokens + cache_creation_input_tokens</c>
    /// (disjoint); cached = cache read; cache write = cache creation; completion = <c>output_tokens</c>
    /// (thinking included); reasoning = <c>output_tokens_details.thinking_tokens</c>, else
    /// <c>reasoning_tokens</c>. Values saturate to u32. Null when absent.
    /// </summary>
    public static Usage? ParseUsage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var input = Count(usage, "input_tokens") ?? 0;
        var read = Count(usage, "cache_read_input_tokens") ?? 0;
        var creation = Count(usage, "cache_creation_input_tokens") ?? 0;
        var details = usage.TryGetProperty("output_tokens_details", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        var reasoning = details.ValueKind == JsonValueKind.Object
            ? Count(details, "thinking_tokens") ?? Count(details, "reasoning_tokens") ?? 0
            : 0;
        var prompt = (uint)Math.Min((ulong)input + read + creation, uint.MaxValue);
        return new Usage(prompt, Count(usage, "output_tokens") ?? 0, read, reasoning, creation);
    }

    /// <summary>PRV-044: <c>usage.server_tool_use.web_search_requests</c>.</summary>
    internal static int SearchCount(JsonElement usage) =>
        usage.ValueKind == JsonValueKind.Object
        && usage.TryGetProperty("server_tool_use", out var server) && server.ValueKind == JsonValueKind.Object
        && Count(server, "web_search_requests") is { } n
            ? (int)Math.Min(n, int.MaxValue)
            : 0;

    /// <summary>PRV-012: the classified error of <c>type:"error"</c> or an error object, overflow wording mapped (PRV-027).</summary>
    internal static ProviderError? BodyError(JsonElement root) =>
        ErrorFields.FromRoot(root) is { } fields ? Classify(fields) : null;

    /// <summary>A body or stream error object, read in the Anthropic dialect (PRV-012, PRV-019, PRV-023, PRV-027).</summary>
    internal static ProviderError Classify(ErrorFields fields) =>
        ContextOverflowWording.ForBody(ErrorClassifier.ClassifyBodyError(fields, ConnectionKind.Anthropic), fields);

    private static AnthropicTurn Failed(ProviderError error) => new(error, false, [], null);

    // PRV-041: a null or missing input is "{}"; anything else is its JSON text (malformed input stays data).
    private static string InputText(JsonElement block) =>
        block.TryGetProperty("input", out var input) && input.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? input.GetRawText()
            : "{}";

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
