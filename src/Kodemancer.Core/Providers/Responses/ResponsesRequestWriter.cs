using System.Buffers;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// Writes the stateless Responses request body (PRV-031..PRV-033, PRV-003, PRV-064). Fields in order:
/// model, instructions, input, tools, reasoning, text, max_output_tokens, prompt_cache_key, store,
/// include, stream. Never <c>previous_response_id</c>: the whole conversation is resent. No
/// temperature and no tool_choice (as on Chat, M1-08). <c>web_search_max_uses</c> has no Responses field.
/// </summary>
public static class ResponsesRequestWriter
{
    /// <summary>PRV-032: the fixed hint added when JSON mode is on and the input never says "json".</summary>
    public const string JsonHint = "Respond in JSON.";

    /// <summary>What <c>include</c> asks for, so reasoning can be resent with <c>store:false</c> (PRV-033).</summary>
    public const string EncryptedReasoning = "reasoning.encrypted_content";

    public static Result<byte[], ProviderError> Write(ModelRequest request, bool stream) =>
        Write(request, stream, summary: true, include: true);

    /// <param name="summary">False drops <c>reasoning.summary</c> (PRV-026 <c>reasoning_summary</c> step).</param>
    /// <param name="include">False drops the encrypted-reasoning <c>include</c> (<c>reasoning_include</c> step).</param>
    public static Result<byte[], ProviderError> Write(ModelRequest request, bool stream, bool summary, bool include)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", request.Model);
            // PRV-031: every system message, joined with a blank line, is the instructions.
            var system = request.Messages.Where(m => m.Role == MessageRole.System).Select(m => m.Text).ToArray();
            if (system.Length > 0)
            {
                json.WriteString("instructions", string.Join("\n\n", system));
            }
            json.WriteStartArray("input");
            var written = ResponsesInputWriter.Write(json, request.Messages, request.ResponseJson && !MentionsJson(request.Messages));
            if (written is not null)
            {
                return written;
            }
            json.WriteEndArray();
            WriteTools(json, request);
            if (request.Effort is { } effort)
            {
                // PRV-003, PRV-031: streaming with effort also asks for the reasoning summary.
                json.WriteStartObject("reasoning");
                json.WriteString("effort", ChatRequestWriter.EffortText(effort));
                if (stream && summary)
                {
                    json.WriteString("summary", "auto");
                }
                json.WriteEndObject();
            }
            if (request.ResponseJson)
            {
                json.WriteStartObject("text");
                json.WriteStartObject("format");
                json.WriteString("type", "json_object");
                json.WriteEndObject();
                json.WriteEndObject();
            }
            if (request.MaxOutputTokens is { } max)
            {
                json.WriteNumber("max_output_tokens", max);
            }
            if (!string.IsNullOrEmpty(request.CacheKey))
            {
                json.WriteString("prompt_cache_key", request.CacheKey); // PRV-064: omitted when empty.
            }
            json.WriteBoolean("store", false);
            if (request.Effort is not null && include)
            {
                // Stateless reasoning resend needs the encrypted content (M1-09 Decision Log).
                json.WriteStartArray("include");
                json.WriteStringValue(EncryptedReasoning);
                json.WriteEndArray();
            }
            if (stream)
            {
                json.WriteBoolean("stream", true);
            }
            json.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>PRV-032: does any non-system message say "json" (case-insensitive)? Instructions do not count.</summary>
    private static bool MentionsJson(IEnumerable<ChatMessage> messages) =>
        messages.Where(m => m.Role != MessageRole.System).Any(m => m.Parts.Any(p => p switch
        {
            TextPart t => Has(t.Text),
            ToolResultPart r => Has(r.Content),
            _ => false,
        }));

    private static bool Has(string text) => text.Contains("json", StringComparison.OrdinalIgnoreCase);

    // PRV-031: flat function tools with an explicit strict:false (omitting it attempts strict
    // normalization of the schema); web_search adds {type:"web_search"}.
    private static void WriteTools(Utf8JsonWriter json, ModelRequest request)
    {
        if (request.Tools.Count == 0 && !request.WebSearch)
        {
            return;
        }
        json.WriteStartArray("tools");
        foreach (var tool in request.Tools)
        {
            json.WriteStartObject();
            json.WriteString("type", "function");
            json.WriteString("name", tool.Name);
            json.WriteString("description", tool.Description);
            json.WritePropertyName("parameters");
            tool.ParametersSchema.WriteTo(json);
            json.WriteBoolean("strict", false);
            json.WriteEndObject();
        }
        if (request.WebSearch)
        {
            json.WriteStartObject();
            json.WriteString("type", "web_search");
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
