using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Builds the Interactions <c>input</c> steps (PRV-047, PRV-048, PRV-057, PRV-058):
/// <list type="bullet">
/// <item>system messages are skipped (they are the top-level <c>system_instruction</c>);</item>
/// <item>consecutive user content merges into one <c>{type:"user_input", content:[...]}</c> with
/// <c>{type:"text", text}</c> and <c>{type:"image", mime_type, data:&lt;base64&gt;}</c> (a URL image is
/// <c>{type:"image", mime_type, uri}</c>); empty text is dropped and a user message left empty adds nothing;</item>
/// <item>an assistant turn is its replayed steps (see <see cref="GeminiReplay"/>);</item>
/// <item>a tool result is <c>{type:"function_result", name, call_id, result:{content:[{type:"text", text}]}}</c>;
/// <c>name</c> comes from the call with that id in the history, else the placeholder <c>"function"</c>
/// (the API rejects an empty name); an empty result is sent as empty text.</item>
/// </list>
/// Fails locally, before sending, on a tool result without a call id (PRV-057), a call without an id, a tool
/// message without a result, or an image outside a user message.
/// </summary>
internal static class GeminiInputWriter
{
    public static Result<IReadOnlyList<string>, ProviderError> Build(IReadOnlyList<ChatMessage> messages)
    {
        var steps = new List<string>(messages.Count);
        var user = new List<string>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            if (message.Role != MessageRole.User && message.Role != MessageRole.System)
            {
                Flush(steps, user);
            }
            switch (message.Role)
            {
                case MessageRole.System:
                    break;
                case MessageRole.User:
                    user.AddRange(UserContent(message));
                    break;
                case MessageRole.Assistant:
                    if (message.Parts.OfType<ImagePart>().Any())
                    {
                        return new ProviderError.InvalidConfig("image_outside_user_message");
                    }
                    var turn = GeminiReplay.Turn(message);
                    if (!turn.TryGetValue(out var replayed))
                    {
                        return turn.Error;
                    }
                    foreach (var call in message.ToolCalls)
                    {
                        names[call.Id] = call.Name;
                    }
                    steps.AddRange(replayed);
                    break;
                case MessageRole.Tool:
                    var results = Results(message, names);
                    if (!results.TryGetValue(out var written))
                    {
                        return results.Error;
                    }
                    steps.AddRange(written);
                    break;
                default:
                    return new ProviderError.InvalidConfig("unknown_role");
            }
        }
        Flush(steps, user);
        return Result.Ok<IReadOnlyList<string>, ProviderError>(steps);
    }

    private static void Flush(List<string> steps, List<string> user)
    {
        if (user.Count == 0)
        {
            return;
        }
        var content = user.ToArray();
        user.Clear();
        steps.Add(GeminiSteps.Json(w =>
        {
            w.WriteString("type", GeminiSteps.UserInput);
            w.WriteStartArray("content");
            foreach (var item in content)
            {
                w.WriteRawValue(item);
            }
            w.WriteEndArray();
        }));
    }

    private static IEnumerable<string> UserContent(ChatMessage message)
    {
        foreach (var part in message.Parts)
        {
            switch (part)
            {
                case TextPart { Text.Length: > 0 } text:
                    yield return TextItem(text.Text);
                    break;
                case ImagePart image:
                    yield return GeminiSteps.Json(w =>
                    {
                        w.WriteString("type", "image");
                        w.WriteString("mime_type", image.MediaType);
                        if (image.Data is { } data)
                        {
                            w.WriteString("data", Convert.ToBase64String(data.Span));
                        }
                        else
                        {
                            w.WriteString("uri", image.Url!.AbsoluteUri);
                        }
                    });
                    break;
                default:
                    break; // Empty text and parts with no place in a user message.
            }
        }
    }

    private static string TextItem(string text) => GeminiSteps.Json(w =>
    {
        w.WriteString("type", GeminiSteps.Text);
        w.WriteString("text", text);
    });

    // PRV-047, PRV-057: each result names its call; the name comes from the history.
    private static Result<IReadOnlyList<string>, ProviderError> Results(ChatMessage message, Dictionary<string, string> names)
    {
        var results = message.Parts.OfType<ToolResultPart>().ToArray();
        if (results.Length == 0 || message.Parts.OfType<ImagePart>().Any())
        {
            return new ProviderError.InvalidConfig(results.Length == 0 ? "tool_message_without_result" : "image_outside_user_message");
        }
        var steps = new List<string>(results.Length);
        foreach (var result in results)
        {
            if (ToolCallIds.IsMissing(result.CallId))
            {
                return new ProviderError.InvalidConfig("tool_result_without_call_id");
            }
            var name = names.TryGetValue(result.CallId, out var found) && found.Length > 0 ? found : GeminiSteps.PlaceholderName;
            steps.Add(GeminiSteps.Json(w =>
            {
                w.WriteString("type", GeminiSteps.FunctionResult);
                w.WriteString("name", name);
                w.WriteString("call_id", result.CallId);
                w.WriteStartObject("result");
                w.WriteStartArray("content");
                w.WriteRawValue(TextItem(result.Content));
                w.WriteEndArray();
                w.WriteEndObject();
            }));
        }
        return Result.Ok<IReadOnlyList<string>, ProviderError>(steps);
    }
}
