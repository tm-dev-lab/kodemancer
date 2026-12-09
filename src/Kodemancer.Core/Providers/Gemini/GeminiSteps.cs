using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Facts about Interactions steps shared by the reader, the stream accumulator and the replay (PRV-047,
/// PRV-048, PRV-050): one definition, so a stored step set is read back exactly as it was parsed.
/// Steps are kept as canonical text (compact, relaxed escaping, values and key order unchanged) written
/// from <see cref="JsonElement"/>, which never throws on duplicate keys: such data stays data.
/// </summary>
internal static class GeminiSteps
{
    public const string UserInput = "user_input";
    public const string ModelOutput = "model_output";
    public const string Thought = "thought";
    public const string FunctionCall = "function_call";
    public const string FunctionResult = "function_result";
    public const string GoogleSearchCall = "google_search_call";
    public const string Text = "text";

    /// <summary>PRV-048: the documented signature that skips thought-signature validation.</summary>
    public const string BypassSignature = "skip_thought_signature_validator";

    /// <summary>PRV-048: the bypass step, inserted once before the first call of a turn without a signed thought.</summary>
    public const string BypassThought = """{"type":"thought","signature":"skip_thought_signature_validator"}""";

    /// <summary>PRV-047: the name sent with a result whose call is not in the history (the API rejects an empty name).</summary>
    public const string PlaceholderName = "function";

    // Signatures are base64: '+' and '/' stay as sent; non-ASCII stays readable.
    public static readonly JavaScriptEncoder Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    /// <summary>Parsing that rejects duplicate keys up front (stream events, arguments written back).</summary>
    public static readonly JsonDocumentOptions NoDuplicates = new() { AllowDuplicateProperties = false };

    /// <summary>The step's <c>type</c>, or null.</summary>
    public static string? Type(JsonElement step) => ChatResponseReader.Text(step, "type");

    /// <summary>A thought that carries a non-empty signature: the only thought worth resending (PRV-048).</summary>
    public static bool IsSignedThought(JsonElement step) =>
        Type(step) == Thought && !string.IsNullOrEmpty(ChatResponseReader.Text(step, "signature"));

    /// <summary>
    /// PRV-048: an internal tool step (<c>*_call</c>/<c>*_result</c> other than the function ones) is kept
    /// only when it carries a signature.
    /// </summary>
    public static bool IsInternalTool(string? type) =>
        type is not null and not FunctionCall and not FunctionResult && (type.EndsWith("_call", StringComparison.Ordinal) || type.EndsWith("_result", StringComparison.Ordinal));

    /// <summary>The canonical text of a step: compact, relaxed escaping, every value and key kept in order.</summary>
    public static string Canonical(JsonElement step) => Json(w => step.WriteTo(w), wrap: false);

    /// <summary>
    /// PRV-050: the text parts of one <c>model_output</c> are a single text.
    /// </summary>
    public static string OutputText(JsonElement step)
    {
        var text = new StringBuilder();
        if (step.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in content.EnumerateArray().Where(p => Type(p) == Text))
            {
                text.Append(ChatResponseReader.Text(part, "text"));
            }
        }
        return text.ToString();
    }

    /// <summary>PRV-050: separate outputs are joined with a paragraph break.</summary>
    public static string JoinText(string text, string next) => text.Length == 0 ? next : text + "\n\n" + next;

    /// <summary>PRV-050: <c>arguments</c> may be null (<c>"{}"</c>), a string (as is) or an object (its JSON text).</summary>
    public static string ArgumentsText(JsonElement step) =>
        step.TryGetProperty("arguments", out var arguments) ? arguments.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => "{}",
            JsonValueKind.String => arguments.GetString() ?? "{}",
            _ => Json(w => arguments.WriteTo(w), wrap: false),
        } : "{}";

    /// <summary>
    /// PRV-059: a call's arguments as the object sent in <c>function_call.arguments</c>. Invalid JSON, a
    /// non-object or an object with duplicate keys becomes <c>{}</c> (as Anthropic's write-back, M1-10).
    /// </summary>
    public static string ArgumentsObject(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson, NoDuplicates);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? Canonical(doc.RootElement) : "{}";
        }
        catch (JsonException)
        {
            return "{}";
        }
    }

    /// <summary>
    /// A stored <c>function_call</c> with its <c>id</c> and <c>arguments</c> set (PRV-058 mirroring, PRV-059
    /// rewritten arguments); every other field keeps its value and order.
    /// </summary>
    public static string WithCall(JsonElement step, string id, string? argumentsObject) => Json(w =>
    {
        var wroteId = false;
        var wroteArguments = false;
        foreach (var property in step.EnumerateObject())
        {
            w.WritePropertyName(property.Name);
            if (property.NameEquals("id"))
            {
                w.WriteStringValue(id);
                wroteId = true;
            }
            else if (property.NameEquals("arguments") && argumentsObject is not null)
            {
                w.WriteRawValue(argumentsObject);
                wroteArguments = true;
            }
            else
            {
                property.Value.WriteTo(w);
            }
        }
        if (!wroteId)
        {
            w.WriteString("id", id);
        }
        if (!wroteArguments && argumentsObject is not null)
        {
            w.WritePropertyName("arguments");
            w.WriteRawValue(argumentsObject);
        }
    });

    /// <summary>Compact JSON written by <paramref name="body"/>: inside an object when <paramref name="wrap"/>.</summary>
    public static string Json(Action<Utf8JsonWriter> body, bool wrap = true)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = Encoder }))
        {
            if (wrap)
            {
                json.WriteStartObject();
            }
            body(json);
            if (wrap)
            {
                json.WriteEndObject();
            }
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
