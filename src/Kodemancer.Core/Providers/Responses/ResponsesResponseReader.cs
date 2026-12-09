using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// Parses a Responses object (PRV-034, PRV-012, PRV-033): the non-streaming body, and the final
/// <c>response</c> of a stream, so both paths build the response the same way (PRV-001, PRV-035).
/// </summary>
public static class ResponsesResponseReader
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
            return ParseResponse(doc.RootElement);
        }
    }

    /// <summary>
    /// A response object. Status (PRV-034): <c>completed</c> is ok; <c>incomplete</c> for
    /// <c>max_output_tokens</c> is ok and truncated; any other <c>incomplete</c> is bad-response
    /// <c>incomplete(reason)</c> (throttled for a throttle reason, PRV-019); any other status is
    /// <c>unsupported_status</c>. A missing status is read as completed (some compatible servers omit it).
    /// </summary>
    public static Result<ModelResponse, ProviderError> ParseResponse(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
        {
            return new ProviderError.BadResponse(BadResponseKind.InvalidJson);
        }
        if (BodyError(response) is { } error)
        {
            return error; // PRV-012: a non-null error is an error, whatever the status says.
        }
        var truncated = false;
        switch (ChatResponseReader.Text(response, "status"))
        {
            case null or "completed":
                break;
            case "incomplete":
                var reason = response.TryGetProperty("incomplete_details", out var details)
                    ? ChatResponseReader.Text(details, "reason")
                    : null;
                if (reason != "max_output_tokens")
                {
                    return ErrorClassifier.ClassifyIncomplete(reason);
                }
                truncated = true;
                break;
            case var other:
                return new ProviderError.BadResponse(BadResponseKind.UnsupportedStatus, ProviderCode.TryCreate(other));
        }
        var usage = response.TryGetProperty("usage", out var u) ? ParseUsage(u) : null;
        var output = response.TryGetProperty("output", out var o) && o.ValueKind == JsonValueKind.Array ? o : default;
        return Assemble(output, truncated, usage);
    }

    /// <summary>
    /// PRV-034, PRV-066: <c>input_tokens</c>/<c>output_tokens</c>, cached from
    /// <c>input_tokens_details.cached_tokens</c>, reasoning from <c>output_tokens_details.reasoning_tokens</c>
    /// (already inside output). Values saturate to u32; cache-write is null. Null when absent.
    /// </summary>
    public static Usage? ParseUsage(JsonElement usage)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return new Usage(
            Count(usage, "input_tokens") ?? 0,
            Count(usage, "output_tokens") ?? 0,
            Nested(usage, "input_tokens_details", "cached_tokens") ?? 0,
            Nested(usage, "output_tokens_details", "reasoning_tokens") ?? 0,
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

    /// <summary>
    /// PRV-033/PRV-034: message text, <c>function_call</c> calls (id = <c>call_id</c>), and every output
    /// item kept verbatim as an opaque part for the next turn, except <c>web_search_call</c> (counted, not
    /// resendable). A call's non-string arguments are normalized in its stored item. Finish is tool calls
    /// when calls arrived, else max tokens when truncated, else end turn; no text and no call is <c>empty</c>.
    /// </summary>
    private static Result<ModelResponse, ProviderError> Assemble(JsonElement output, bool truncated, Usage? usage)
    {
        var text = string.Empty;
        var calls = new List<ContentPart>();
        var items = new List<ContentPart>();
        var searches = 0;
        if (output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
            {
                var raw = item.GetRawText();
                switch (ResponsesItems.Type(item))
                {
                    case ResponsesItems.WebSearchCall:
                        searches++;
                        continue; // PRV-033: rejected on resend with store:false.
                    case ResponsesItems.Message:
                        text = ResponsesItems.JoinParagraph(text, ResponsesItems.MessageText(item));
                        break;
                    case ResponsesItems.FunctionCall:
                        // Malformed arguments stay text: the loop reports them to the model as data.
                        var id = ResponsesItems.CallId(item); // Empty: the loop assigns a synthetic id (LTP-009).
                        var arguments = ResponsesItems.Arguments(item);
                        calls.Add(new ToolCallPart(id, ChatResponseReader.Text(item, "name") ?? string.Empty, arguments));
                        if (ResponsesItems.ArgumentsNeedNormalizing(item))
                        {
                            // An item that cannot be edited stays as received; the replay rebuilds its turn.
                            raw = ResponsesItems.WithCall(raw, id, arguments) ?? raw;
                        }
                        break;
                    default:
                        break;
                }
                items.Add(new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, raw));
            }
        }
        if (text.Length == 0 && calls.Count == 0)
        {
            return new ProviderError.BadResponse(BadResponseKind.Empty);
        }
        var parts = new List<ContentPart>(calls.Count + items.Count + 1);
        if (text.Length > 0)
        {
            parts.Add(new TextPart(text));
        }
        parts.AddRange(calls);
        parts.AddRange(items);
        var stop = calls.Count > 0 ? StopReason.ToolCalls : truncated ? StopReason.MaxTokens : StopReason.EndTurn;
        return new ModelResponse(new ChatMessage(MessageRole.Assistant, parts), stop, usage) { WebSearchCalls = searches };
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
