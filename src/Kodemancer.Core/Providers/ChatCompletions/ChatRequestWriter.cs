using System.Buffers;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>
/// Writes the Chat Completions request body (PRV-028, PRV-003, PRV-030). Fields in order: model,
/// messages, tools, reasoning_effort, response_format, max tokens, stream, stream_options.
/// <c>web_search</c> and <c>cache_key</c> are ignored on Chat (PRV-028). No temperature and no
/// tool_choice are sent: the canonical request has neither, so the server defaults (auto) apply.
/// </summary>
public static class ChatRequestWriter
{
    public static Result<byte[], ProviderError> Write(ModelRequest request, MaxTokensField maxTokensField, bool stream) =>
        Write(request, maxTokensField, stream, streamUsage: true);

    /// <param name="streamUsage">False drops <c>stream_options</c> (PRV-026 <c>stream_usage</c> step).</param>
    public static Result<byte[], ProviderError> Write(ModelRequest request, MaxTokensField maxTokensField, bool stream, bool streamUsage)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("model", request.Model);
            json.WriteStartArray("messages");
            foreach (var message in request.Messages)
            {
                var written = WriteMessage(json, message);
                if (!written.IsSuccess)
                {
                    return written.Error;
                }
            }
            json.WriteEndArray();
            WriteTools(json, request.Tools);
            if (request.Effort is { } effort)
            {
                json.WriteString("reasoning_effort", EffortText(effort)); // PRV-003; null effort omits the field.
            }
            if (request.ResponseJson)
            {
                json.WriteStartObject("response_format");
                json.WriteString("type", "json_object");
                json.WriteEndObject();
            }
            if (request.MaxOutputTokens is { } max)
            {
                json.WriteNumber(maxTokensField == MaxTokensField.MaxCompletionTokens ? "max_completion_tokens" : "max_tokens", max);
            }
            if (stream)
            {
                // PRV-030: usage arrives in a final chunk only when asked for.
                json.WriteBoolean("stream", true);
                if (streamUsage)
                {
                    json.WriteStartObject("stream_options");
                    json.WriteBoolean("include_usage", true);
                    json.WriteEndObject();
                }
            }
            json.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static string EffortText(Effort effort) => effort switch
    {
        Effort.Low => "low",
        Effort.Medium => "medium",
        Effort.High => "high",
        _ => throw new ArgumentOutOfRangeException(nameof(effort), effort, null),
    };

    private static Result<bool, ProviderError> WriteMessage(Utf8JsonWriter json, ChatMessage message)
    {
        switch (message.Role)
        {
            case MessageRole.System:
                WriteText(json, "system", message.Text);
                return true;
            case MessageRole.User:
                return WriteUser(json, message);
            case MessageRole.Assistant:
                return WriteAssistant(json, message);
            case MessageRole.Tool:
                return WriteToolResults(json, message);
            default:
                return new ProviderError.InvalidConfig("unknown_role");
        }
    }

    private static void WriteText(Utf8JsonWriter json, string role, string text)
    {
        json.WriteStartObject();
        json.WriteString("role", role);
        json.WriteString("content", text);
        json.WriteEndObject();
    }

    // PRV-028: a user message with images is a content array of text and image_url parts.
    private static Result<bool, ProviderError> WriteUser(Utf8JsonWriter json, ChatMessage message)
    {
        if (!message.Parts.OfType<ImagePart>().Any())
        {
            WriteText(json, "user", message.Text);
            return true;
        }
        json.WriteStartObject();
        json.WriteString("role", "user");
        json.WriteStartArray("content");
        foreach (var part in message.Parts)
        {
            switch (part)
            {
                case TextPart text:
                    json.WriteStartObject();
                    json.WriteString("type", "text");
                    json.WriteString("text", text.Text);
                    json.WriteEndObject();
                    break;
                case ImagePart image:
                    json.WriteStartObject();
                    json.WriteString("type", "image_url");
                    json.WriteStartObject("image_url");
                    json.WriteString("url", ImageUrl(image));
                    json.WriteEndObject();
                    json.WriteEndObject();
                    break;
                default:
                    break; // Other parts have no place in a Chat user message.
            }
        }
        json.WriteEndArray();
        json.WriteEndObject();
        return true;
    }

    private static string ImageUrl(ImagePart image) =>
        image.Data is { } data
            ? "data:" + image.MediaType + ";base64," + Convert.ToBase64String(data.Span)
            : image.Url!.AbsoluteUri;

    // PRV-028: tool calls are {id, type:"function", function:{name, arguments:<string>}}. Opaque items of
    // other protocols have no Chat form and are not sent. Images belong to user messages only (PRV-002).
    private static Result<bool, ProviderError> WriteAssistant(Utf8JsonWriter json, ChatMessage message)
    {
        if (message.Parts.OfType<ImagePart>().Any())
        {
            return new ProviderError.InvalidConfig("image_outside_user_message");
        }
        var calls = message.ToolCalls;
        json.WriteStartObject();
        json.WriteString("role", "assistant");
        var text = message.Text;
        if (text.Length == 0 && calls.Count > 0)
        {
            json.WriteNull("content");
        }
        else
        {
            json.WriteString("content", text);
        }
        if (calls.Count > 0)
        {
            json.WriteStartArray("tool_calls");
            foreach (var call in calls)
            {
                // LTP-009/PRV-058: the loop fills missing ids before the call is stored; an id still
                // missing here would orphan its result, so it fails locally before sending.
                if (ToolCallIds.IsMissing(call.Id))
                {
                    return new ProviderError.InvalidConfig("tool_call_without_id");
                }
                json.WriteStartObject();
                json.WriteString("id", call.Id);
                json.WriteString("type", "function");
                json.WriteStartObject("function");
                json.WriteString("name", call.Name);
                json.WriteString("arguments", call.ArgumentsJson);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        json.WriteEndObject();
        return true;
    }

    // PRV-028: each result is {role:"tool", tool_call_id, content}. PRV-057 applied to Chat as well.
    private static Result<bool, ProviderError> WriteToolResults(Utf8JsonWriter json, ChatMessage message)
    {
        var results = message.Parts.OfType<ToolResultPart>().ToArray();
        if (results.Length == 0 || message.Parts.OfType<ImagePart>().Any())
        {
            return new ProviderError.InvalidConfig(results.Length == 0 ? "tool_message_without_result" : "image_outside_user_message");
        }
        foreach (var result in results)
        {
            if (ToolCallIds.IsMissing(result.CallId))
            {
                return new ProviderError.InvalidConfig("tool_result_without_call_id");
            }
            json.WriteStartObject();
            json.WriteString("role", "tool");
            json.WriteString("tool_call_id", result.CallId);
            json.WriteString("content", result.Content);
            json.WriteEndObject();
        }
        return true;
    }

    // PRV-028: {type:"function", function:{name, description, parameters}}.
    private static void WriteTools(Utf8JsonWriter json, EquatableList<ToolDefinition> tools)
    {
        if (tools.Count == 0)
        {
            return;
        }
        json.WriteStartArray("tools");
        foreach (var tool in tools)
        {
            json.WriteStartObject();
            json.WriteString("type", "function");
            json.WriteStartObject("function");
            json.WriteString("name", tool.Name);
            json.WriteString("description", tool.Description);
            json.WritePropertyName("parameters");
            tool.ParametersSchema.WriteTo(json);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
