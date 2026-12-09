using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// PRV-048, PRV-058, PRV-059: an assistant turn as the steps resent in <c>input</c>.
/// <para>
/// The stored steps go back verbatim (signed <c>thought</c>, <c>model_output</c>, <c>function_call</c>, internal
/// tool steps) when they still describe the canonical message: every stored item is a Gemini step, at least
/// one is a <c>thought</c> or <c>model_output</c> (PRV-048), the stored text equals the message text and the
/// k-th stored <c>function_call</c> has the k-th call's name. Then:
/// </para>
/// <list type="bullet">
/// <item>a <c>function_call</c> whose <c>id</c> differs from the call's gets the call's id (PRV-058: the synthetic
/// id the loop filled when the provider omitted it); its thought stays, the id is not signed content;</item>
/// <item>a <c>function_call</c> whose arguments differ from the call's is rewritten and the turn's thoughts are
/// dropped (PRV-059: signatures bind to the original content);</item>
/// <item>empty <c>model_output</c> steps are dropped (PRV-048).</item>
/// </list>
/// <para>
/// Otherwise (no stored steps: released by the loop after a prefix change, LTP-027; another provider's turn;
/// a mismatch) the turn is rebuilt: a <c>model_output</c> when there is text, then one <c>function_call</c>
/// per call with its arguments as an object (invalid becomes <c>{}</c>).
/// </para>
/// <para>
/// In every case, a turn whose first <c>function_call</c> has no signed thought before it gets the bypass
/// thought once, right before that call (PRV-048: the API rejects a call without one). A real signed thought
/// before the call means no bypass.
/// </para>
/// </summary>
internal static class GeminiReplay
{
    public static Result<IReadOnlyList<string>, ProviderError> Turn(ChatMessage assistant)
    {
        var calls = assistant.ToolCalls;
        // LTP-009/PRV-058: the loop fills missing ids before the call is stored; one still missing would
        // orphan its result, so it fails locally before sending.
        if (calls.Any(c => ToolCallIds.IsMissing(c.Id)))
        {
            return new ProviderError.InvalidConfig("tool_call_without_id");
        }
        var stored = assistant.ProviderItems.ToArray();
        var steps = stored.Length > 0 && stored.All(i => i.Family == ProtocolFamily.Gemini)
            ? Replay(stored, assistant.Text, calls)
            : null;
        return Result.Ok<IReadOnlyList<string>, ProviderError>(WithBypass(steps ?? Rebuild(assistant.Text, calls)));
    }

    /// <summary>The stored steps, mirrored; null when they do not describe the message.</summary>
    private static List<(string Raw, string Type)>? Replay(OpaqueProviderItem[] stored, string text, IReadOnlyList<ToolCallPart> calls)
    {
        var steps = new List<(string Raw, string Type)>(stored.Length);
        var storedText = string.Empty;
        var callIndex = 0;
        var rewritten = false;
        var spoken = false;
        foreach (var item in stored)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(item.RawJson);
            }
            catch (JsonException)
            {
                return null; // Not resendable as a step; rebuild from the message.
            }
            using (doc)
            {
                var step = doc.RootElement;
                var type = step.ValueKind == JsonValueKind.Object ? GeminiSteps.Type(step) : null;
                switch (type)
                {
                    case GeminiSteps.ModelOutput:
                        spoken = true;
                        var piece = GeminiSteps.OutputText(step);
                        if (piece.Length > 0)
                        {
                            storedText = GeminiSteps.JoinText(storedText, piece);
                            steps.Add((item.RawJson, type));
                        }
                        break;
                    case GeminiSteps.Thought:
                        spoken = true;
                        steps.Add((item.RawJson, type));
                        break;
                    case GeminiSteps.FunctionCall:
                        if (callIndex >= calls.Count || ChatResponseReader.Text(step, "name") != calls[callIndex].Name)
                        {
                            return null;
                        }
                        steps.Add((Mirror(item.RawJson, step, calls[callIndex], ref rewritten), type));
                        callIndex++;
                        break;
                    case not null when GeminiSteps.IsInternalTool(type):
                        steps.Add((item.RawJson, type));
                        break;
                    default:
                        return null; // Not a model step (PRV-048: a turn is Gemini only if all items are steps).
                }
            }
        }
        if (!spoken || callIndex != calls.Count || storedText != text)
        {
            return null;
        }
        // PRV-059: rewritten arguments invalidate the turn's signed thoughts.
        return rewritten ? steps.Where(s => s.Type != GeminiSteps.Thought).ToList() : steps;
    }

    private static string Mirror(string raw, JsonElement step, ToolCallPart call, ref bool rewritten)
    {
        var sameArguments = SameArguments(step, call.ArgumentsJson);
        if (sameArguments && ChatResponseReader.Text(step, "id") == call.Id)
        {
            return raw;
        }
        rewritten |= !sameArguments;
        return GeminiSteps.WithCall(step, call.Id, sameArguments ? null : GeminiSteps.ArgumentsObject(call.ArgumentsJson));
    }

    // The arguments as the reader gave them to the loop, or the same JSON value.
    private static bool SameArguments(JsonElement step, string argumentsJson)
    {
        if (GeminiSteps.ArgumentsText(step) == argumentsJson)
        {
            return true;
        }
        if (!step.TryGetProperty("arguments", out var stored) || stored.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson, GeminiSteps.NoDuplicates);
            return JsonElement.DeepEquals(stored, doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A rebuilt turn: text as one <c>model_output</c>, then one <c>function_call</c> per call.</summary>
    private static List<(string Raw, string Type)> Rebuild(string text, IReadOnlyList<ToolCallPart> calls)
    {
        var steps = new List<(string Raw, string Type)>(calls.Count + 1);
        if (text.Length > 0)
        {
            steps.Add((OutputStep(text), GeminiSteps.ModelOutput));
        }
        foreach (var call in calls)
        {
            steps.Add((GeminiSteps.Json(w =>
            {
                w.WriteString("type", GeminiSteps.FunctionCall);
                w.WriteString("id", call.Id);
                w.WriteString("name", call.Name);
                w.WritePropertyName("arguments");
                w.WriteRawValue(GeminiSteps.ArgumentsObject(call.ArgumentsJson));
            }), GeminiSteps.FunctionCall));
        }
        return steps;
    }

    /// <summary>A <c>model_output</c> step with one text part.</summary>
    public static string OutputStep(string text) => GeminiSteps.Json(w =>
    {
        w.WriteString("type", GeminiSteps.ModelOutput);
        w.WriteStartArray("content");
        w.WriteStartObject();
        w.WriteString("type", GeminiSteps.Text);
        w.WriteString("text", text);
        w.WriteEndObject();
        w.WriteEndArray();
    });

    // PRV-048: once, before the first call, unless a signed thought already precedes it.
    private static List<string> WithBypass(List<(string Raw, string Type)> steps)
    {
        var first = steps.FindIndex(s => s.Type == GeminiSteps.FunctionCall);
        var signed = first > 0 && steps.Take(first).Any(s => s.Type == GeminiSteps.Thought && IsSigned(s.Raw));
        var raw = steps.Select(s => s.Raw).ToList();
        if (first >= 0 && !signed)
        {
            raw.Insert(first, GeminiSteps.BypassThought);
        }
        return raw;
    }

    private static bool IsSigned(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return GeminiSteps.IsSignedThought(doc.RootElement);
    }
}
