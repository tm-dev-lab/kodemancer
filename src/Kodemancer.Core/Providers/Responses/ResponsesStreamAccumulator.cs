using System.Buffers;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// Accumulates one Responses SSE stream (PRV-035, PRV-062). Each event goes to <see cref="Feed"/>,
/// which returns the event kind (for the cut diagnosis), adds the deltas to emit and, for an
/// <c>error</c> or <c>response.failed</c> event, returns the error. <c>response.completed</c> and
/// <c>response.incomplete</c> set <see cref="Final"/>, parsed by the non-streaming reader (PRV-001).
/// Not thread-safe; one per attempt.
/// </summary>
public sealed class ResponsesStreamAccumulator
{
    private readonly SortedDictionary<int, string> _items = [];
    private int _nextIndex;

    /// <summary>The parsed final response once a terminal event arrived; null before that.</summary>
    public Result<ModelResponse, ProviderError>? Final { get; private set; }

    /// <summary>One fed event: its kind and, for an error event, the classified error.</summary>
    public readonly record struct Fed(string? Kind, ProviderError? Error);

    /// <summary>Takes one SSE event; appends deltas to <paramref name="deltas"/>.</summary>
    public Fed Feed(SseEvent sse, List<StreamEvent> deltas)
    {
        ArgumentNullException.ThrowIfNull(sse);
        ArgumentNullException.ThrowIfNull(deltas);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(sse.Data);
        }
        catch (JsonException)
        {
            return new Fed(sse.Name, null); // Unparseable data (e.g. "[DONE]") is ignored, as on Chat (PRV-030).
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Fed(sse.Name, null);
            }
            // PRV-035: the event type comes from the JSON type, falling back to the SSE event name.
            var kind = ChatResponseReader.Text(root, "type") ?? sse.Name;
            return new Fed(kind, Dispatch(kind, root, deltas));
        }
    }

    private ProviderError? Dispatch(string? kind, JsonElement root, List<StreamEvent> deltas)
    {
        switch (kind)
        {
            case "response.output_text.delta" or "response.refusal.delta":
                // Refusal text is part of the message text (PRV-034), so it streams as text.
                AddText(deltas, Delta(root), reasoning: false);
                break;
            case "response.reasoning_summary_text.delta" or "response.reasoning_text.delta":
                AddText(deltas, Delta(root), reasoning: true);
                break;
            case "response.output_item.added":
                if (root.TryGetProperty("item", out var added) && ResponsesItems.Type(added) == ResponsesItems.FunctionCall)
                {
                    var id = ResponsesItems.CallId(added);
                    var name = ChatResponseReader.Text(added, "name");
                    deltas.Add(new StreamEvent.ToolCallDelta(OutputIndex(root), id.Length == 0 ? null : id, string.IsNullOrEmpty(name) ? null : name, string.Empty));
                }
                break;
            case "response.function_call_arguments.delta":
                if (Delta(root) is { Length: > 0 } fragment)
                {
                    deltas.Add(new StreamEvent.ToolCallDelta(OutputIndex(root), null, null, fragment));
                }
                break;
            case "response.output_item.done":
                if (root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
                {
                    var index = root.TryGetProperty("output_index", out var i) && i.TryGetInt32(out var parsed) ? parsed : _nextIndex;
                    _items[index] = item.GetRawText();
                    _nextIndex = Math.Max(_nextIndex, index + 1);
                }
                break;
            case "response.completed" or "response.incomplete":
                if (root.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object)
                {
                    ReportUsage(response, deltas);
                    Final = Assemble(response);
                }
                else
                {
                    Final = new ProviderError.BadResponse(BadResponseKind.InvalidJson);
                }
                break;
            case "response.failed":
                // PRV-035: the error comes from response.error; usage is still recorded (PRV-066).
                var failed = root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
                if (failed.ValueKind == JsonValueKind.Object)
                {
                    ReportUsage(failed, deltas);
                }
                var cause = failed.ValueKind == JsonValueKind.Object && failed.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object
                    ? ErrorFields.FromErrorObject(e)
                    : new ErrorFields(null, null, null, null);
                return Classify(cause);
            case "error":
                return Classify(StreamErrorFields(root));
            default:
                break;
        }
        return null;
    }

    /// <summary>
    /// PRV-035, PRV-062: the final object is <c>event.response</c>. A filled <c>output</c> is the source
    /// of truth; a missing, null or empty one is rebuilt from the stored items in index order.
    /// </summary>
    private Result<ModelResponse, ProviderError> Assemble(JsonElement response)
    {
        var hasOutput = response.TryGetProperty("output", out var output)
            && output.ValueKind == JsonValueKind.Array && output.GetArrayLength() > 0;
        if (hasOutput || _items.Count == 0)
        {
            return ResponsesResponseReader.ParseResponse(response);
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            foreach (var property in response.EnumerateObject().Where(p => p.Name != "output"))
            {
                property.WriteTo(json);
            }
            json.WriteStartArray("output");
            foreach (var raw in _items.Values)
            {
                json.WriteRawValue(raw);
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        using var rebuilt = JsonDocument.Parse(buffer.WrittenMemory);
        return ResponsesResponseReader.ParseResponse(rebuilt.RootElement);
    }

    // PRV-008: an event-type "error" is not a code; the code is nested (error.code) or top-level.
    private static ErrorFields StreamErrorFields(JsonElement root)
    {
        if (root.TryGetProperty("error", out var nested) && nested.ValueKind == JsonValueKind.Object)
        {
            return ErrorFields.FromErrorObject(nested);
        }
        var fields = ErrorFields.FromErrorObject(root);
        return fields.Type == "error" ? fields with { Type = null } : fields;
    }

    private static ProviderError Classify(ErrorFields fields) =>
        ContextOverflowWording.ForBody(ErrorClassifier.ClassifyBodyError(fields, ConnectionKind.ApiKey), fields);

    private static void ReportUsage(JsonElement response, List<StreamEvent> deltas)
    {
        if (response.TryGetProperty("usage", out var u) && ResponsesResponseReader.ParseUsage(u) is { } usage)
        {
            deltas.Add(new StreamEvent.UsageReported(usage));
        }
    }

    private static void AddText(List<StreamEvent> deltas, string? text, bool reasoning)
    {
        if (string.IsNullOrEmpty(text))
        {
            return; // PRV-055: empty deltas are not emitted.
        }
        deltas.Add(reasoning ? new StreamEvent.ReasoningDelta(text) : new StreamEvent.TextDelta(text));
    }

    private static string? Delta(JsonElement root) => ChatResponseReader.Text(root, "delta");

    private int OutputIndex(JsonElement root) =>
        root.TryGetProperty("output_index", out var i) && i.TryGetInt32(out var parsed) ? parsed : _nextIndex;
}
