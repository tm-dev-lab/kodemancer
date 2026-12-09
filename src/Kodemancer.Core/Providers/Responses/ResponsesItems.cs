using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// Facts about Responses output items shared by the reader (what becomes text and calls) and the
/// writer (what is resent): one definition, so a stored item set is read back exactly as it was
/// parsed (PRV-033, PRV-034).
/// </summary>
internal static class ResponsesItems
{
    public const string Message = "message";
    public const string FunctionCall = "function_call";
    public const string Reasoning = "reasoning";
    public const string WebSearchCall = "web_search_call";

    // Rewritten items keep '+', '/' and non-ASCII text as is (encrypted content is base64).
    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The item's <c>type</c>, or null.</summary>
    public static string? Type(JsonElement item) => ChatResponseReader.Text(item, "type");

    /// <summary>PRV-034: a message item's <c>output_text.text</c> and <c>refusal.refusal</c> parts, concatenated.</summary>
    public static string MessageText(JsonElement item)
    {
        if (!item.TryGetProperty("content", out var content))
        {
            return string.Empty;
        }
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString() ?? string.Empty;
        }
        if (content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        var text = string.Empty;
        foreach (var part in content.EnumerateArray())
        {
            text += ChatResponseReader.Text(part, "type") switch
            {
                "output_text" => ChatResponseReader.Text(part, "text") ?? string.Empty,
                "refusal" => ChatResponseReader.Text(part, "refusal") ?? string.Empty,
                _ => string.Empty,
            };
        }
        return text;
    }

    /// <summary>
    /// PRV-034: distinct message items are separated by exactly one blank line: the previous text
    /// loses its trailing whitespace and the next its leading newlines.
    /// </summary>
    public static string JoinParagraph(string previous, string next)
    {
        if (previous.Length == 0)
        {
            return next;
        }
        if (next.Length == 0)
        {
            return previous;
        }
        return previous.TrimEnd() + "\n\n" + next.TrimStart('\r', '\n');
    }

    /// <summary>The call's <c>call_id</c> (PRV-034: the tool-call id); empty when the provider omitted it.</summary>
    public static string CallId(JsonElement item) => ChatResponseReader.Text(item, "call_id") ?? string.Empty;

    /// <summary>PRV-033: arguments as text; an object is serialized and a missing or null value is <c>""</c>.</summary>
    public static string Arguments(JsonElement item) =>
        item.TryGetProperty("arguments", out var args) ? ChatResponseReader.ArgumentsText(args) : string.Empty;

    /// <summary>True when the arguments are not already a string, so the stored item must be normalized (PRV-033).</summary>
    public static bool ArgumentsNeedNormalizing(JsonElement item) =>
        !item.TryGetProperty("arguments", out var args) || args.ValueKind != JsonValueKind.String;

    /// <summary>
    /// A reasoning item can be resent with <c>store:false</c> only with its <c>encrypted_content</c>:
    /// without it the server looks the id up in storage that does not exist, and rejects the request.
    /// </summary>
    public static bool IsResendableReasoning(JsonElement item) =>
        ChatResponseReader.Text(item, "encrypted_content") is { Length: > 0 };

    /// <summary>
    /// A function_call item with its <c>call_id</c> and <c>arguments</c> set (PRV-058 mirroring,
    /// PRV-059 rewritten arguments, PRV-033 normalization). Every other field keeps its value and order.
    /// Null when the item cannot be edited (see <see cref="TryEdit"/>).
    /// </summary>
    public static string? WithCall(string rawItem, string callId, string arguments) =>
        TryEdit(rawItem, node =>
        {
            node["call_id"] = callId;
            node["arguments"] = arguments;
        });

    /// <summary>The item without its <c>id</c> (review round 1, F-01); null when it cannot be edited.</summary>
    public static string? WithoutId(string rawItem) => TryEdit(rawItem, node => node.Remove("id"));

    /// <summary>
    /// Applies <paramref name="edit"/> to the item as a JSON object and re-serializes it. A stored or
    /// tampered item that is not an editable object (not JSON, not an object, duplicate keys) yields
    /// null instead of an exception, so callers fall back to rebuilding the turn.
    /// </summary>
    public static string? TryEdit(string rawItem, Action<JsonObject> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        try
        {
            if (JsonNode.Parse(rawItem) is not JsonObject node)
            {
                return null;
            }
            edit(node);
            return node.ToJsonString(RelaxedJson);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null; // Duplicate keys surface as ArgumentException on first access.
        }
    }
}
