using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// Facts about Messages content blocks shared by the reader (what becomes text and calls), the stream
/// accumulator and the replay (what is resent): one definition, so a stored block set is read back
/// exactly as it was parsed (PRV-040, PRV-041).
/// </summary>
internal static class AnthropicBlocks
{
    public const string Text = "text";
    public const string ToolUse = "tool_use";
    public const string Thinking = "thinking";
    public const string RedactedThinking = "redacted_thinking";
    public const string ToolResult = "tool_result";

    /// <summary>The marker every breakpoint carries (PRV-063). Default 5-minute TTL.</summary>
    public const string CacheControl = "\"cache_control\":{\"type\":\"ephemeral\"}";

    // Blocks keep '+', '/', quotes-free text and non-ASCII as is (signatures are base64).
    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static JsonSerializerOptions Json => RelaxedJson;

    /// <summary>The block's <c>type</c>, or null.</summary>
    public static string? Type(JsonElement block) => ChatResponseReader.Text(block, "type");

    /// <summary>The block's <c>type</c>, or null.</summary>
    public static string? Type(JsonObject block) =>
        block.TryGetPropertyValue("type", out var t) && t is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>A <c>thinking</c> or <c>redacted_thinking</c> block: signed reasoning bound to its prefix (PRV-040, PRV-060).</summary>
    public static bool IsReasoning(string? type) => type is Thinking or RedactedThinking;

    /// <summary>
    /// Parsing that rejects duplicate keys up front. A <see cref="JsonNode"/> built from JSON with duplicate keys
    /// throws only later, on first access or write; rejecting them at parse keeps those failures results.
    /// </summary>
    public static readonly JsonDocumentOptions NoDuplicates = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// The canonical text of a block: every value kept (signatures, ids, inputs, server-tool results), the
    /// JSON layout normalized (compact, relaxed escaping). Both the blocking body and the assembled stream
    /// go through it, so the two paths store the same items (PRV-001, PRV-045). Null when the block cannot
    /// be re-serialized (duplicate keys), which the reader treats like a missing block.
    /// </summary>
    public static string? Canonical(JsonElement block)
    {
        try
        {
            return JsonNode.Parse(block.GetRawText()) is JsonObject node ? node.ToJsonString(RelaxedJson) : null;
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// PRV-041: consecutive text blocks are one text (citations split text into blocks); text blocks
    /// separated by other blocks are joined with a paragraph break.
    /// </summary>
    public static string JoinText(string text, string next, bool adjacent) =>
        text.Length == 0 ? next : adjacent ? text + next : text + "\n\n" + next;

    /// <summary>
    /// PRV-041: a reply wrapped in a <c>```json … ```</c> or bare <c>``` … ```</c> fence loses the fence.
    /// Anything else is returned unchanged.
    /// </summary>
    public static string Unfence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal) || !trimmed.EndsWith("```", StringComparison.Ordinal) || trimmed.Length < 6)
        {
            return text;
        }
        var firstLine = trimmed.IndexOf('\n', StringComparison.Ordinal);
        if (firstLine < 0)
        {
            return text;
        }
        var label = trimmed[3..firstLine].Trim();
        if (label.Length > 0 && !label.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }
        return trimmed[(firstLine + 1)..^3].Trim();
    }

    /// <summary>
    /// PRV-063: the block with the cache breakpoint marker spliced before its closing brace. Only blocks the
    /// writer built itself (compact objects) go through here, so every other byte stays as it was sent
    /// on the previous request and the cached prefix is not disturbed.
    /// </summary>
    public static string WithCacheControl(string rawBlock) => rawBlock[..^1] + "," + CacheControl + "}";

    /// <summary>
    /// A stored <c>tool_use</c> with its <c>id</c> and <c>input</c> set (PRV-058 mirroring, PRV-059 rewritten
    /// input). Every other field keeps its value and order. Null when it cannot be edited.
    /// </summary>
    public static string? WithToolUse(string rawBlock, string id, JsonNode input)
    {
        try
        {
            if (JsonNode.Parse(rawBlock) is not JsonObject node)
            {
                return null;
            }
            node["id"] = id;
            node["input"] = input;
            return node.ToJsonString(RelaxedJson);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// PRV-040: a tool call's arguments as the <c>input</c> object; invalid or non-object arguments become <c>{}</c>.
    /// </summary>
    public static JsonObject InputObject(string argumentsJson)
    {
        try
        {
            return JsonNode.Parse(argumentsJson, documentOptions: NoDuplicates) is JsonObject obj ? obj : new JsonObject();
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return new JsonObject();
        }
    }
}
