using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Responses;

/// <summary>
/// Writes the <c>input</c> items of a Responses request (PRV-031..PRV-033, PRV-057, PRV-058). System
/// messages are skipped (they are the instructions). Fails locally, before sending, on a request the
/// API would reject: a tool result without a call id (PRV-057) or whose call is not in the input
/// before it (an orphan <c>function_call_output</c>), a call without an id, or an image outside a
/// user message.
/// </summary>
internal static class ResponsesInputWriter
{
    /// <summary>Writes the items into an open array; returns the config error, or null.</summary>
    /// <param name="jsonHint">PRV-032: append <see cref="ResponsesRequestWriter.JsonHint"/> to the last user message.</param>
    public static ProviderError? Write(Utf8JsonWriter json, IReadOnlyList<ChatMessage> messages, bool jsonHint)
    {
        var hintAt = jsonHint ? LastUser(messages) : -1;
        var declared = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var error = message.Role switch
            {
                MessageRole.System => null,
                MessageRole.User => WriteUser(json, message, i == hintAt),
                MessageRole.Assistant => WriteAssistant(json, message, declared),
                MessageRole.Tool => WriteToolResults(json, message, declared),
                _ => new ProviderError.InvalidConfig("unknown_role"),
            };
            if (error is not null)
            {
                return error;
            }
        }
        if (jsonHint && hintAt < 0)
        {
            // PRV-032: with no user message, a user message with only the hint.
            json.WriteStartObject();
            json.WriteString("role", "user");
            json.WriteString("content", ResponsesRequestWriter.JsonHint);
            json.WriteEndObject();
        }
        return null;
    }

    private static int LastUser(IReadOnlyList<ChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role == MessageRole.User)
            {
                return i;
            }
        }
        return -1;
    }

    // PRV-031: text-only is {role:"user", content:"..."}; with images, a content array of input_text
    // and input_image parts. PRV-032: the hint joins the last text with a blank line.
    private static ProviderError? WriteUser(Utf8JsonWriter json, ChatMessage message, bool hint)
    {
        json.WriteStartObject();
        json.WriteString("role", "user");
        if (!message.Parts.OfType<ImagePart>().Any())
        {
            json.WriteString("content", hint ? WithHint(message.Text) : message.Text);
            json.WriteEndObject();
            return null;
        }
        var lastText = -1;
        for (var p = 0; p < message.Parts.Count; p++)
        {
            lastText = message.Parts[p] is TextPart ? p : lastText;
        }
        json.WriteStartArray("content");
        for (var p = 0; p < message.Parts.Count; p++)
        {
            switch (message.Parts[p])
            {
                case TextPart text:
                    WriteInputText(json, hint && p == lastText ? WithHint(text.Text) : text.Text);
                    break;
                case ImagePart image:
                    json.WriteStartObject();
                    json.WriteString("type", "input_image");
                    json.WriteString("image_url", ImageUrl(image));
                    json.WriteEndObject();
                    break;
                default:
                    break; // Other parts have no place in a user message.
            }
        }
        if (hint && lastText < 0)
        {
            WriteInputText(json, ResponsesRequestWriter.JsonHint);
        }
        json.WriteEndArray();
        json.WriteEndObject();
        return null;
    }

    private static void WriteInputText(Utf8JsonWriter json, string text)
    {
        json.WriteStartObject();
        json.WriteString("type", "input_text");
        json.WriteString("text", text);
        json.WriteEndObject();
    }

    private static string WithHint(string text) =>
        text.Length == 0 ? ResponsesRequestWriter.JsonHint : text + "\n\n" + ResponsesRequestWriter.JsonHint;

    private static string ImageUrl(ImagePart image) =>
        image.Data is { } data
            ? "data:" + image.MediaType + ";base64," + Convert.ToBase64String(data.Span)
            : image.Url!.AbsoluteUri;

    // PRV-033: stored items verbatim (mirrored), or rebuilt items; see ResponsesReplay.
    private static ProviderError? WriteAssistant(Utf8JsonWriter json, ChatMessage message, HashSet<string> declared)
    {
        if (message.Parts.OfType<ImagePart>().Any())
        {
            return new ProviderError.InvalidConfig("image_outside_user_message");
        }
        var items = ResponsesReplay.Items(message);
        if (!items.TryGetValue(out var raw))
        {
            return items.Error;
        }
        foreach (var item in raw)
        {
            json.WriteRawValue(item);
        }
        foreach (var call in message.ToolCalls)
        {
            declared.Add(call.Id);
        }
        return null;
    }

    // PRV-031: each result is {type:"function_call_output", call_id, output}. PRV-057.
    private static ProviderError.InvalidConfig? WriteToolResults(Utf8JsonWriter json, ChatMessage message, HashSet<string> declared)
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
            if (!declared.Contains(result.CallId))
            {
                return new ProviderError.InvalidConfig("tool_result_without_call");
            }
            json.WriteStartObject();
            json.WriteString("type", "function_call_output");
            json.WriteString("call_id", result.CallId);
            json.WriteString("output", result.Content);
            json.WriteEndObject();
        }
        return null;
    }
}
