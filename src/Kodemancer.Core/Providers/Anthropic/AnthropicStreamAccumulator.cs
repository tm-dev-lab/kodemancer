using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// Accumulates one Messages SSE stream (PRV-045). Each event goes to <see cref="Feed"/>, which returns
/// the event kind (for the cut diagnosis), adds the deltas to emit and, for an <c>error</c> event, returns
/// the error. <c>message_stop</c> (or <see cref="Finish"/> at the end of the body once a
/// <c>stop_reason</c> arrived) assembles the message and parses it with the non-streaming reader (PRV-001).
/// Not thread-safe; one per attempt.
/// </summary>
internal sealed class AnthropicStreamAccumulator(bool responseJson)
{
    private readonly SortedDictionary<int, JsonObject> _blocks = [];
    private readonly Dictionary<int, StringBuilder> _inputs = [];
    private readonly JsonObject _usage = [];
    private string? _stopReason;

    /// <summary>The parsed message once it is complete; null before that.</summary>
    public AnthropicTurn? Final { get; private set; }

    /// <summary>One fed event: its kind and, for an error event, the classified error.</summary>
    public readonly record struct Fed(string? Kind, ProviderError? Error);

    public Fed Feed(SseEvent sse, List<StreamEvent> deltas)
    {
        ArgumentNullException.ThrowIfNull(sse);
        ArgumentNullException.ThrowIfNull(deltas);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(sse.Data, AnthropicBlocks.NoDuplicates);
        }
        catch (JsonException)
        {
            return new Fed(sse.Name, null); // Unparseable data (duplicate keys included) is ignored.
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Fed(sse.Name, null);
            }
            // PRV-045: the event type is the JSON type, falling back to the SSE event name.
            var kind = ChatResponseReader.Text(root, "type") ?? sse.Name;
            return new Fed(kind, Dispatch(kind, root, deltas));
        }
    }

    /// <summary>
    /// PRV-045: at the end of the body, a stream that saw a <c>stop_reason</c> is complete even without
    /// <c>message_stop</c>; without either it stays incomplete (<see cref="Final"/> null, a <c>no_final</c> cut).
    /// </summary>
    public void Finish()
    {
        if (Final is null && _stopReason is not null)
        {
            Final = Assemble();
        }
    }

    private ProviderError? Dispatch(string? kind, JsonElement root, List<StreamEvent> deltas)
    {
        switch (kind)
        {
            case "message_start":
                if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
                    && message.TryGetProperty("usage", out var startUsage))
                {
                    MergeUsage(startUsage, deltas);
                }
                break;
            case "content_block_start":
                Start(Index(root), root, deltas);
                break;
            case "content_block_delta":
                if (root.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                {
                    Delta(Index(root), delta, deltas);
                }
                break;
            case "content_block_stop":
                Close(Index(root));
                break;
            case "message_delta":
                if (root.TryGetProperty("delta", out var md) && ChatResponseReader.Text(md, "stop_reason") is { } stop)
                {
                    _stopReason = stop;
                }
                if (root.TryGetProperty("usage", out var deltaUsage))
                {
                    MergeUsage(deltaUsage, deltas);
                }
                break;
            case "message_stop":
                Final ??= Assemble();
                break;
            case "error":
                // PRV-008: the event type "error" is not a code; the code is the nested error's type.
                var fields = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object
                    ? ErrorFields.FromErrorObject(e)
                    : new ErrorFields(null, null, ChatResponseReader.Text(root, "message"), null);
                return AnthropicResponseReader.Classify(fields);
            default:
                break; // ping and unknown events.
        }
        return null;
    }

    // PRV-045: the block is inserted at its index; deltas that arrived before it are merged into it.
    private void Start(int index, JsonElement root, List<StreamEvent> deltas)
    {
        if (!root.TryGetProperty("content_block", out var start) || start.ValueKind != JsonValueKind.Object
            || JsonNode.Parse(start.GetRawText()) is not JsonObject block)
        {
            return;
        }
        if (_blocks.TryGetValue(index, out var early))
        {
            foreach (var field in new[] { "text", "thinking", "signature" })
            {
                if (Str(early, field) is { } more)
                {
                    block[field] = (Str(block, field) ?? string.Empty) + more;
                }
            }
            if (early["citations"] is JsonArray cited)
            {
                var into = Citations(block);
                foreach (var c in cited)
                {
                    into.Add(c?.DeepClone());
                }
            }
        }
        _blocks[index] = block;
        if (AnthropicBlocks.Type(block) == AnthropicBlocks.ToolUse)
        {
            deltas.Add(new StreamEvent.ToolCallDelta(index, Str(block, "id"), Str(block, "name"), string.Empty));
        }
    }

    private void Delta(int index, JsonElement delta, List<StreamEvent> deltas)
    {
        if (!_blocks.TryGetValue(index, out var block))
        {
            block = []; // A delta before its start: kept untyped until the start arrives (PRV-045).
            _blocks[index] = block;
        }
        switch (ChatResponseReader.Text(delta, "type"))
        {
            case "text_delta":
                Append(block, "text", ChatResponseReader.Text(delta, "text"), deltas, d => new StreamEvent.TextDelta(d));
                break;
            case "thinking_delta":
                Append(block, "thinking", ChatResponseReader.Text(delta, "thinking"), deltas, d => new StreamEvent.ReasoningDelta(d));
                break;
            case "signature_delta":
                Append(block, "signature", ChatResponseReader.Text(delta, "signature"), null, null);
                break;
            case "input_json_delta":
                var fragment = ChatResponseReader.Text(delta, "partial_json") ?? string.Empty;
                (_inputs.TryGetValue(index, out var buffer) ? buffer : _inputs[index] = new StringBuilder()).Append(fragment);
                if (fragment.Length > 0 && AnthropicBlocks.Type(block) == AnthropicBlocks.ToolUse)
                {
                    deltas.Add(new StreamEvent.ToolCallDelta(index, null, null, fragment));
                }
                break;
            case "citations_delta":
                if (delta.TryGetProperty("citation", out var citation))
                {
                    Citations(block).Add(JsonNode.Parse(citation.GetRawText()));
                }
                break;
            default:
                break;
        }
    }

    // PRV-045: valid object JSON replaces the input; an empty buffer keeps the start's; invalid JSON (a cut) is {}.
    private void Close(int index)
    {
        if (!_inputs.Remove(index, out var buffer) || buffer.Length == 0 || !_blocks.TryGetValue(index, out var block))
        {
            return;
        }
        JsonNode? input;
        try
        {
            input = JsonNode.Parse(buffer.ToString());
        }
        catch (JsonException)
        {
            input = null;
        }
        block["input"] = input as JsonObject ?? new JsonObject();
    }

    private AnthropicTurn Assemble()
    {
        foreach (var index in _inputs.Keys.ToArray())
        {
            Close(index); // A block without content_block_stop closes here.
        }
        var message = new JsonObject
        {
            ["type"] = "message",
            ["role"] = "assistant",
            // PRV-045: blocks without a type (a delta with no start) are dropped.
            ["content"] = new JsonArray(_blocks.Values.Where(b => AnthropicBlocks.Type(b) is not null).Select(b => (JsonNode)b.DeepClone()).ToArray()),
            ["stop_reason"] = _stopReason,
            ["usage"] = _usage.DeepClone(),
        };
        using var doc = JsonDocument.Parse(message.ToJsonString());
        return AnthropicResponseReader.ParseMessage(doc.RootElement, responseJson);
    }

    // PRV-045: non-null usage fields override (they are totals); PRV-066: reported usage is kept even if cut.
    private void MergeUsage(JsonElement usage, List<StreamEvent> deltas)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        foreach (var field in usage.EnumerateObject().Where(f => f.Value.ValueKind != JsonValueKind.Null))
        {
            _usage[field.Name] = JsonNode.Parse(field.Value.GetRawText());
        }
        using var doc = JsonDocument.Parse(_usage.ToJsonString());
        if (AnthropicResponseReader.ParseUsage(doc.RootElement) is { } parsed)
        {
            deltas.Add(new StreamEvent.UsageReported(parsed));
        }
    }

    private static void Append(JsonObject block, string field, string? piece, List<StreamEvent>? deltas, Func<string, StreamEvent>? emit)
    {
        if (string.IsNullOrEmpty(piece))
        {
            return; // PRV-055: empty deltas are not emitted.
        }
        block[field] = (Str(block, field) ?? string.Empty) + piece;
        if (deltas is not null && emit is not null)
        {
            deltas.Add(emit(piece));
        }
    }

    private static JsonArray Citations(JsonObject block)
    {
        if (block["citations"] is JsonArray existing)
        {
            return existing;
        }
        var created = new JsonArray();
        block["citations"] = created;
        return created;
    }

    private static string? Str(JsonObject block, string name) =>
        block[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private int Index(JsonElement root) =>
        root.TryGetProperty("index", out var i) && i.TryGetInt32(out var parsed) ? parsed : (_blocks.Count == 0 ? 0 : _blocks.Keys.Max());
}
