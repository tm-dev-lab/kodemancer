using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Parses an Interactions reply (PRV-012, PRV-048, PRV-050, PRV-051): the non-streaming body and the
/// interaction a stream assembles go through the same code, so both build the same response (PRV-001).
/// The returned steps are read from <c>outputs</c>, falling back to <c>steps</c> (to confirm at real
/// validation, Decision Log M1-11).
/// </summary>
public static class GeminiResponseReader
{
    /// <summary>PRV-050: the statuses a reply may end with.</summary>
    public static IReadOnlySet<string> AcceptedStatuses { get; } = new HashSet<string>(["completed", "requires_action", "incomplete"], StringComparer.Ordinal);

    /// <summary>Parses a non-streaming body.</summary>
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
            return ParseInteraction(doc.RootElement);
        }
    }

    /// <summary>An interaction object: <c>status</c>, its steps and <c>usage</c>.</summary>
    internal static Result<ModelResponse, ProviderError> ParseInteraction(JsonElement interaction)
    {
        if (interaction.ValueKind != JsonValueKind.Object)
        {
            return new ProviderError.BadResponse(BadResponseKind.InvalidJson);
        }
        if (BodyError(interaction) is { } error)
        {
            return error; // PRV-012: an error object in a 200 body is an error.
        }
        var steps = new List<string>();
        var list = interaction.TryGetProperty("outputs", out var outputs) && outputs.ValueKind == JsonValueKind.Array ? outputs
            : interaction.TryGetProperty("steps", out var named) && named.ValueKind == JsonValueKind.Array ? named
            : default;
        if (list.ValueKind == JsonValueKind.Array)
        {
            // PRV-052: untyped steps are dropped.
            steps.AddRange(list.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object && GeminiSteps.Type(s) is not null).Select(GeminiSteps.Canonical));
        }
        var usage = interaction.TryGetProperty("usage", out var u) ? ParseUsage(u) : null;
        return FromSteps(steps, ChatResponseReader.Text(interaction, "status"), usage);
    }

    /// <summary>
    /// Builds the response from canonical steps (PRV-050): text from <c>model_output</c> (one text per step,
    /// outputs joined with a paragraph break), calls from <c>function_call</c> (an empty id is left for the loop
    /// to fill, LTP-009). Stored as opaque parts for the next turn (PRV-048): signed thoughts, non-empty
    /// outputs, calls and internal tool steps that carry a signature. Status: completed, requires_action and
    /// incomplete are accepted (a missing status reads as completed), anything else is
    /// <c>unsupported_status</c>. No text and no call: <c>incomplete(max_output_tokens)</c> on incomplete,
    /// otherwise <c>empty</c>. Finish: tool calls, else max tokens on incomplete, else end turn.
    /// </summary>
    internal static Result<ModelResponse, ProviderError> FromSteps(IReadOnlyList<string> steps, string? status, Usage? usage)
    {
        status ??= "completed";
        if (!AcceptedStatuses.Contains(status))
        {
            return new ProviderError.BadResponse(BadResponseKind.UnsupportedStatus, ProviderCode.TryCreate(status));
        }
        var text = string.Empty;
        var calls = new List<ToolCallPart>();
        var items = new List<ContentPart>(steps.Count);
        var searches = 0;
        foreach (var raw in steps)
        {
            using var doc = JsonDocument.Parse(raw);
            var step = doc.RootElement;
            var type = GeminiSteps.Type(step);
            var keep = false;
            switch (type)
            {
                case GeminiSteps.ModelOutput:
                    var piece = GeminiSteps.OutputText(step);
                    keep = piece.Length > 0; // PRV-048: empty outputs are filtered out.
                    text = keep ? GeminiSteps.JoinText(text, piece) : text;
                    break;
                case GeminiSteps.Thought:
                    keep = GeminiSteps.IsSignedThought(step);
                    break;
                case GeminiSteps.FunctionCall:
                    calls.Add(new ToolCallPart(
                        ChatResponseReader.Text(step, "id") ?? string.Empty,
                        ChatResponseReader.Text(step, "name") ?? string.Empty,
                        GeminiSteps.ArgumentsText(step)));
                    keep = true;
                    break;
                case not null when GeminiSteps.IsInternalTool(type):
                    searches += type == GeminiSteps.GoogleSearchCall ? SearchQueries(step) : 0;
                    keep = !string.IsNullOrEmpty(ChatResponseReader.Text(step, "signature"));
                    break;
                default:
                    break; // Input steps echoed back and unknown steps are not part of the model's turn.
            }
            if (keep)
            {
                items.Add(new OpaqueProviderItem(ProtocolFamily.Gemini, raw));
            }
        }
        var incomplete = status == "incomplete";
        if (text.Length == 0 && calls.Count == 0)
        {
            return incomplete
                ? new ProviderError.BadResponse(BadResponseKind.Incomplete, ProviderCode.TryCreate("max_output_tokens"))
                : new ProviderError.BadResponse(BadResponseKind.Empty);
        }
        var parts = new List<ContentPart>(calls.Count + items.Count + 1);
        if (text.Length > 0)
        {
            parts.Add(new TextPart(text));
        }
        parts.AddRange(calls);
        parts.AddRange(items);
        var stop = calls.Count > 0 ? StopReason.ToolCalls : incomplete ? StopReason.MaxTokens : StopReason.EndTurn;
        return new ModelResponse(new ChatMessage(MessageRole.Assistant, parts), stop, usage) { WebSearchCalls = searches };
    }

    /// <summary>
    /// PRV-050, PRV-066: prompt = <c>total_input_tokens</c> (cached included) + <c>total_tool_use_tokens</c>;
    /// completion = <c>total_output_tokens + total_thought_tokens</c> (disjoint; thinking is billed as output);
    /// cached = <c>total_cached_tokens</c>; reasoning = <c>total_thought_tokens</c>; no cache write. Values
    /// saturate to u32. Null when absent.
    /// </summary>
    public static Usage? ParseUsage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var thought = Count(usage, "total_thought_tokens");
        var prompt = Saturate(Count(usage, "total_input_tokens") + Count(usage, "total_tool_use_tokens"));
        var completion = Saturate(Count(usage, "total_output_tokens") + thought);
        return new Usage(prompt, completion, Saturate(Count(usage, "total_cached_tokens")), Saturate(thought), null);
    }

    /// <summary>PRV-012: the classified error of an error object, overflow wording mapped (PRV-027).</summary>
    internal static ProviderError? BodyError(JsonElement root) =>
        ErrorFields.FromRoot(root) is { } fields ? Classify(fields) : null;

    /// <summary>A body or stream error object, read in the Gemini dialect (PRV-012, PRV-019, PRV-023, PRV-027).</summary>
    internal static ProviderError Classify(ErrorFields fields) =>
        ContextOverflowWording.ForBody(ErrorClassifier.ClassifyBodyError(fields, ConnectionKind.GoogleGemini), fields);

    // PRV-051: arguments.queries.length, at least 1 per call.
    private static int SearchQueries(JsonElement step) =>
        step.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Object
        && arguments.TryGetProperty("queries", out var queries) && queries.ValueKind == JsonValueKind.Array
            ? Math.Max(1, queries.GetArrayLength())
            : 1;

    private static ulong Count(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }
        if (value.TryGetUInt64(out var whole))
        {
            return Math.Min(whole, uint.MaxValue);
        }
        return value.TryGetDouble(out var real) && real > 0 ? (ulong)Math.Min(real, uint.MaxValue) : 0;
    }

    private static uint Saturate(ulong value) => (uint)Math.Min(value, uint.MaxValue);
}
