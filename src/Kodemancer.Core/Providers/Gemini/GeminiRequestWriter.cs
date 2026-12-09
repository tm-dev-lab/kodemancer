using System.Buffers;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Writes the Interactions request body (PRV-047, PRV-003, PRV-022, PRV-051, PRV-065). Fields in order:
/// <c>model</c>, <c>store:false</c>, <c>input</c>, <c>system_instruction</c>, <c>tools</c>,
/// <c>response_format</c>, <c>generation_config</c>, <c>stream</c>. There are no cache markers (PRV-065):
/// the prefix stays byte-stable because system, tools and every earlier step are written the same way
/// on every step. Tools used only by the history are not declared (PRV-037 does not apply to Gemini).
/// No temperature and no tool choice (as the other adapters).
/// </summary>
public static class GeminiRequestWriter
{
    /// <summary>The thinking summaries setting sent with an effort (PRV-047).</summary>
    public const string ThinkingSummaries = "auto";

    /// <summary>The per-request settings: the resolved output cap (null when unknown) and streaming.</summary>
    public sealed record Settings(int? MaxOutputTokens, bool Stream)
    {
        /// <summary>PRV-049 step 5: false drops <c>thinking_level</c> (and the summaries with it).</summary>
        public bool ThinkingLevel { get; init; } = true;

        /// <summary>PRV-049 step 2: false drops <c>thinking_summaries</c>.</summary>
        public bool ThinkingSummaries { get; init; } = true;
    }

    public static Result<byte[], ProviderError> Write(ModelRequest request, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        var input = GeminiInputWriter.Build(request.Messages);
        if (!input.TryGetValue(out var steps))
        {
            return input.Error;
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = GeminiSteps.Encoder }))
        {
            json.WriteStartObject();
            json.WriteString("model", request.Model);
            json.WriteBoolean("store", false);
            json.WriteStartArray("input");
            foreach (var step in steps)
            {
                json.WriteRawValue(step);
            }
            json.WriteEndArray();
            WriteSystem(json, request.Messages);
            WriteTools(json, request);
            if (request.ResponseJson)
            {
                // PRV-047: JSON mode without a schema.
                json.WriteStartObject("response_format");
                json.WriteString("type", "text");
                json.WriteString("mime_type", "application/json");
                json.WriteEndObject();
            }
            WriteGenerationConfig(json, settings.ThinkingLevel ? request.Effort : null, settings.ThinkingSummaries, settings.MaxOutputTokens);
            if (settings.Stream)
            {
                json.WriteBoolean("stream", true);
            }
            json.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    // PRV-047: non-empty system messages joined with a blank line into one string.
    private static void WriteSystem(Utf8JsonWriter json, IEnumerable<ChatMessage> messages)
    {
        var system = messages.Where(m => m.Role == MessageRole.System).Select(m => m.Text).Where(t => t.Length > 0).ToArray();
        if (system.Length > 0)
        {
            json.WriteString("system_instruction", string.Join("\n\n", system));
        }
    }

    // PRV-047 flat function tools; PRV-051 google_search at index 0 when requested and not spent.
    private static void WriteTools(Utf8JsonWriter json, ModelRequest request)
    {
        var search = request.WebSearch && request.WebSearchMaxUses is not 0;
        if (!search && request.Tools.Count == 0)
        {
            return;
        }
        json.WriteStartArray("tools");
        if (search)
        {
            json.WriteStartObject();
            json.WriteString("type", "google_search");
            json.WriteEndObject();
        }
        foreach (var tool in request.Tools)
        {
            json.WriteStartObject();
            json.WriteString("type", "function");
            json.WriteString("name", tool.Name);
            json.WriteString("description", tool.Description);
            if (GeminiSchema.HasParameters(tool.ParametersSchema))
            {
                json.WritePropertyName("parameters");
                GeminiSchema.Write(json, tool.ParametersSchema);
            }
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }

    // PRV-003/PRV-047: thinking_level plus thinking_summaries with an effort (no thinking_budget in Interactions);
    // PRV-022: max_output_tokens only when known. Without either there is no generation_config.
    private static void WriteGenerationConfig(Utf8JsonWriter json, Effort? effort, bool summaries, int? maxOutputTokens)
    {
        if (effort is null && maxOutputTokens is null)
        {
            return;
        }
        json.WriteStartObject("generation_config");
        if (effort is { } level)
        {
            json.WriteString("thinking_level", ChatRequestWriter.EffortText(level));
            if (summaries)
            {
                json.WriteString("thinking_summaries", ThinkingSummaries);
            }
        }
        if (maxOutputTokens is { } max)
        {
            json.WriteNumber("max_output_tokens", max);
        }
        json.WriteEndObject();
    }
}
