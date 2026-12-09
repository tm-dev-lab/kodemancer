using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Accumulates one Interactions SSE stream (PRV-052). Each event goes to <see cref="Feed"/>, which returns
/// the event kind (for the cut diagnosis), adds the deltas to emit and, for an <c>error</c> event, returns
/// the error. <c>interaction.completed</c> assembles the interaction and parses it with the non-streaming
/// reader (PRV-001). Without it the stream has no final (a <c>no_final</c> cut), even after <c>[DONE]</c>.
/// Event data with duplicate keys is ignored like unparseable data (M1-10 robustness). Not thread-safe;
/// one per attempt.
/// </summary>
internal sealed class GeminiStreamAccumulator
{
    private readonly SortedDictionary<int, JsonObject> _steps = [];
    private readonly Dictionary<int, List<JsonObject>> _early = [];
    private readonly Dictionary<int, StringBuilder> _arguments = [];
    private readonly Dictionary<int, string> _closedArguments = [];

    /// <summary>The parsed result once the interaction completed; null before that.</summary>
    public Result<ModelResponse, ProviderError>? Final { get; private set; }

    /// <summary>One fed event: its kind and, for an error event, the classified error.</summary>
    public readonly record struct Fed(string? Kind, ProviderError? Error);

    public Fed Feed(SseEvent sse, List<StreamEvent> deltas)
    {
        ArgumentNullException.ThrowIfNull(sse);
        ArgumentNullException.ThrowIfNull(deltas);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(sse.Data, GeminiSteps.NoDuplicates);
        }
        catch (JsonException)
        {
            return new Fed(sse.Name, null); // [DONE], unparseable data and duplicate keys are ignored.
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Fed(sse.Name, null);
            }
            // PRV-052: the event type is the JSON event_type, falling back to the SSE name.
            var kind = ChatResponseReader.Text(root, "event_type") ?? sse.Name;
            return new Fed(kind, Dispatch(kind, root, deltas));
        }
    }

    private ProviderError? Dispatch(string? kind, JsonElement root, List<StreamEvent> deltas)
    {
        switch (kind)
        {
            case "step.start":
                if (root.TryGetProperty("step", out var step) && step.ValueKind == JsonValueKind.Object && Node(step) is { } started)
                {
                    Start(Index(root), started, deltas);
                }
                break;
            case "step.delta":
                if (root.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object && Node(delta) is { } d)
                {
                    Delta(Index(root), d, deltas);
                }
                break;
            case "step.stop":
                Close(Index(root));
                break;
            case "interaction.completed":
                var interaction = root.TryGetProperty("interaction", out var i) && i.ValueKind == JsonValueKind.Object ? i : root;
                if (GeminiResponseReader.BodyError(interaction) is { } failed)
                {
                    return failed;
                }
                var usage = interaction.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object ? u : default;
                if (GeminiResponseReader.ParseUsage(usage) is { } parsed)
                {
                    deltas.Add(new StreamEvent.UsageReported(parsed)); // PRV-066: reported usage is recorded.
                }
                Final ??= Assemble(ChatResponseReader.Text(interaction, "status"), usage);
                break;
            case "error":
                // PRV-008: the event type is not a code; the code is the nested error's. PRV-023: daily quota → limit.
                var fields = ErrorFields.FromRoot(root) ?? new ErrorFields(null, null, ChatResponseReader.Text(root, "message"), null);
                return GeminiResponseReader.Classify(fields);
            default:
                break; // interaction.start, status updates and unknown events.
        }
        return null;
    }

    // PRV-052: the step goes in at its index and the deltas buffered for it are applied, in order.
    private void Start(int index, JsonObject step, List<StreamEvent> deltas)
    {
        _steps[index] = step;
        if (Type(step) == GeminiSteps.FunctionCall)
        {
            deltas.Add(new StreamEvent.ToolCallDelta(index, Str(step, "id"), Str(step, "name"), string.Empty));
        }
        if (_early.Remove(index, out var early))
        {
            foreach (var delta in early)
            {
                Apply(index, step, delta, deltas);
            }
        }
    }

    // PRV-052: text and thought summaries are emitted at once; the delta is applied or buffered for its start.
    private void Delta(int index, JsonObject delta, List<StreamEvent> deltas)
    {
        switch (Type(delta))
        {
            case "text" when Str(delta, "text") is { Length: > 0 } text: // PRV-055: empty deltas are not emitted.
                deltas.Add(new StreamEvent.TextDelta(text));
                break;
            case "thought_summary" when delta["content"] is JsonObject content && Str(content, "text") is { Length: > 0 } summary:
                deltas.Add(new StreamEvent.ReasoningDelta(summary));
                break;
            default:
                break;
        }
        if (_steps.TryGetValue(index, out var step))
        {
            Apply(index, step, delta, deltas);
        }
        else
        {
            (_early.TryGetValue(index, out var list) ? list : _early[index] = []).Add(delta);
        }
    }

    private void Apply(int index, JsonObject step, JsonObject delta, List<StreamEvent> deltas)
    {
        var type = Type(delta);
        switch (type)
        {
            case "text":
                var part = LastText(Array(step, "content"), create: true)!;
                part["text"] = (Str(part, "text") ?? string.Empty) + (Str(delta, "text") ?? string.Empty);
                break;
            case "text_annotation_delta":
                if (delta["annotations"] is JsonArray annotations)
                {
                    var into = Array(LastText(Array(step, "content"), create: true)!, "annotations");
                    foreach (var annotation in annotations)
                    {
                        into.Add(annotation?.DeepClone());
                    }
                }
                break;
            case "thought_summary":
                if (delta["content"] is JsonObject content)
                {
                    var summary = Array(step, "summary");
                    if (Type(content) == GeminiSteps.Text && LastText(summary, create: false) is { } last)
                    {
                        last["text"] = (Str(last, "text") ?? string.Empty) + (Str(content, "text") ?? string.Empty);
                    }
                    else
                    {
                        summary.Add(content.DeepClone());
                    }
                }
                break;
            case "thought_signature":
                step["signature"] = (Str(step, "signature") ?? string.Empty) + (Str(delta, "signature") ?? string.Empty);
                break;
            case "arguments_delta":
                var fragment = Str(delta, "arguments") ?? string.Empty;
                (_arguments.TryGetValue(index, out var buffer) ? buffer : _arguments[index] = new StringBuilder()).Append(fragment);
                if (fragment.Length > 0 && Type(step) == GeminiSteps.FunctionCall)
                {
                    deltas.Add(new StreamEvent.ToolCallDelta(index, null, null, fragment));
                }
                break;
            case not null when type == Type(step):
                // Internal tool steps: the delta carries the step's fields; the start's signature is empty.
                foreach (var (name, value) in delta.Where(f => f.Key != "type").ToArray())
                {
                    step[name] = name == "signature"
                        ? (Str(step, "signature") ?? string.Empty) + (Str(delta, "signature") ?? string.Empty)
                        : value?.DeepClone();
                }
                break;
            default:
                break;
        }
    }

    // PRV-052: a valid object replaces the arguments; an empty buffer keeps the start's; anything else is {}.
    private void Close(int index)
    {
        if (!_arguments.Remove(index, out var buffer) || buffer.Length == 0)
        {
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(buffer.ToString());
            _closedArguments[index] = doc.RootElement.ValueKind == JsonValueKind.Object ? GeminiSteps.Canonical(doc.RootElement) : "{}";
        }
        catch (JsonException)
        {
            _closedArguments[index] = "{}";
        }
    }

    private Result<ModelResponse, ProviderError> Assemble(string? status, JsonElement usage)
    {
        foreach (var index in _arguments.Keys.ToArray())
        {
            Close(index); // A step without step.stop closes here.
        }
        var steps = _steps.Where(s => Type(s.Value) is not null).Select(s => Write(s.Value, _closedArguments.GetValueOrDefault(s.Key))).ToArray();
        return GeminiResponseReader.FromSteps(steps, status, GeminiResponseReader.ParseUsage(usage));
    }

    // The step as canonical text, with the streamed arguments in place of the start's.
    private static string Write(JsonObject step, string? arguments)
    {
        var json = GeminiSteps.Json(w =>
        {
            foreach (var (name, value) in step)
            {
                w.WritePropertyName(name);
                if (name == "arguments" && arguments is not null)
                {
                    w.WriteRawValue(arguments);
                }
                else if (value is null)
                {
                    w.WriteNullValue();
                }
                else
                {
                    value.WriteTo(w);
                }
            }
            if (arguments is not null && !step.ContainsKey("arguments"))
            {
                w.WritePropertyName("arguments");
                w.WriteRawValue(arguments);
            }
        });
        using var doc = JsonDocument.Parse(json);
        return GeminiSteps.Canonical(doc.RootElement);
    }

    private static JsonObject? LastText(JsonArray content, bool create)
    {
        if (content.Count > 0 && content[^1] is JsonObject last && Type(last) == GeminiSteps.Text)
        {
            return last;
        }
        if (!create)
        {
            return null;
        }
        var made = new JsonObject { ["type"] = GeminiSteps.Text, ["text"] = string.Empty };
        content.Add(made);
        return made;
    }

    private static JsonArray Array(JsonObject owner, string name)
    {
        if (owner[name] is JsonArray existing)
        {
            return existing;
        }
        var created = new JsonArray();
        owner[name] = created;
        return created;
    }

    private static JsonObject? Node(JsonElement element) => JsonNode.Parse(element.GetRawText()) as JsonObject;

    private static string? Type(JsonObject node) => Str(node, "type");

    private static string? Str(JsonObject node, string name) =>
        node[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private int Index(JsonElement root) =>
        root.TryGetProperty("index", out var i) && i.TryGetInt32(out var parsed) ? parsed : (_steps.Count == 0 ? 0 : _steps.Keys.Max());
}
