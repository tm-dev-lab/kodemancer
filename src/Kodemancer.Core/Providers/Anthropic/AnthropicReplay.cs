using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// The content blocks of one assistant turn as resent, and whether the turn lost signed reasoning.
/// <see cref="Breaks"/> is true when the turn goes back without the thinking it may have had: no stored
/// Anthropic blocks (released by the loop after a prefix change, LTP-027; another provider's turn), a
/// rebuilt turn, or thinking dropped because a call's input was rewritten (PRV-059).
/// </summary>
internal sealed record ReplayedTurn(IReadOnlyList<ReplayedBlock> Blocks, bool Breaks)
{
    public ReplayedTurn WithoutReasoning() => this with { Blocks = Blocks.Where(b => !b.IsReasoning).ToArray() };
}

internal sealed record ReplayedBlock(string Raw, bool IsReasoning);

/// <summary>
/// PRV-040, PRV-058..PRV-060: an assistant turn goes back as its stored blocks, verbatim (thinking and
/// redacted_thinking with their signatures, text, tool_use, server_tool_use, every *_tool_result), when
/// they still describe the canonical message: the stored text (or its unfenced form) equals the message
/// text and the k-th stored <c>tool_use</c> has the k-th call's name. Then:
/// <list type="bullet">
/// <item>a <c>tool_use</c> whose <c>id</c> differs from the call's is rewritten with the call's id (PRV-058:
/// synthetic ids the loop filled); the turn's thinking stays, since the id comes after it;</item>
/// <item>a <c>tool_use</c> whose <c>input</c> differs from the call's arguments is rewritten, and the whole
/// turn's thinking is dropped (PRV-059: signatures bind to the original content);</item>
/// <item>empty text blocks are dropped (PRV-040).</item>
/// </list>
/// Otherwise the turn is rebuilt from the message: a text block when there is text, then
/// <c>tool_use{id, name, input}</c> per call, with invalid or non-object arguments as <c>{}</c> (PRV-040).
/// </summary>
internal static class AnthropicReplay
{
    public static Result<ReplayedTurn, ProviderError> Turn(ChatMessage assistant)
    {
        var calls = assistant.ToolCalls;
        // LTP-009/PRV-058: the loop fills missing ids before the call is stored; one still missing would
        // orphan its result, so it fails locally before sending.
        if (calls.Any(c => ToolCallIds.IsMissing(c.Id)))
        {
            return new ProviderError.InvalidConfig("tool_call_without_id");
        }
        var stored = assistant.ProviderItems.ToArray();
        // PRV-040: stored blocks are used only when all of them are Anthropic blocks.
        if (stored.Length > 0 && stored.All(i => i.Family == ProtocolFamily.AnthropicMessages)
            && Replay(stored, assistant.Text, calls) is { } replayed)
        {
            return replayed;
        }
        return new ReplayedTurn(Rebuild(assistant.Text, calls), Breaks: true);
    }

    /// <summary>The stored blocks, mirrored; null when they do not describe the message.</summary>
    private static ReplayedTurn? Replay(OpaqueProviderItem[] stored, string text, IReadOnlyList<ToolCallPart> calls)
    {
        var blocks = new List<ReplayedBlock>(stored.Length);
        var storedText = string.Empty;
        var adjacent = false;
        var callIndex = 0;
        var inputRewritten = false;
        foreach (var item in stored)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(item.RawJson);
            }
            catch (JsonException)
            {
                return null; // Not resendable as a block; rebuild from the message.
            }
            using (doc)
            {
                var block = doc.RootElement;
                var type = block.ValueKind == JsonValueKind.Object ? AnthropicBlocks.Type(block) : null;
                if (type is null)
                {
                    return null;
                }
                if (type == AnthropicBlocks.Text)
                {
                    var piece = ChatResponseReader.Text(block, "text") ?? string.Empty;
                    if (piece.Length == 0)
                    {
                        continue;
                    }
                    storedText = AnthropicBlocks.JoinText(storedText, piece, adjacent);
                    adjacent = true;
                    blocks.Add(new ReplayedBlock(item.RawJson, false));
                    continue;
                }
                adjacent = false;
                if (type == AnthropicBlocks.ToolUse)
                {
                    if (callIndex >= calls.Count || ChatResponseReader.Text(block, "name") != calls[callIndex].Name
                        || Mirror(item.RawJson, block, calls[callIndex], ref inputRewritten) is not { } mirrored)
                    {
                        return null;
                    }
                    blocks.Add(new ReplayedBlock(mirrored, false));
                    callIndex++;
                    continue;
                }
                blocks.Add(new ReplayedBlock(item.RawJson, AnthropicBlocks.IsReasoning(type)));
            }
        }
        if (callIndex != calls.Count || (storedText != text && AnthropicBlocks.Unfence(storedText) != text))
        {
            return null;
        }
        var turn = new ReplayedTurn(blocks, Breaks: inputRewritten);
        return inputRewritten ? turn.WithoutReasoning() : turn;
    }

    private static string? Mirror(string raw, JsonElement block, ToolCallPart call, ref bool inputRewritten)
    {
        var input = AnthropicBlocks.InputObject(call.ArgumentsJson);
        var storedInput = block.TryGetProperty("input", out var i) ? i : default;
        var sameInput = storedInput.ValueKind == JsonValueKind.Object && SameJson(storedInput, input);
        if (sameInput && ChatResponseReader.Text(block, "id") == call.Id)
        {
            return raw;
        }
        inputRewritten |= !sameInput;
        return AnthropicBlocks.WithToolUse(raw, call.Id, input);
    }

    private static bool SameJson(JsonElement stored, JsonObject input)
    {
        using var doc = JsonDocument.Parse(input.ToJsonString());
        return JsonElement.DeepEquals(stored, doc.RootElement);
    }

    /// <summary>PRV-040: a rebuilt turn, used when no stored block set describes it.</summary>
    private static List<ReplayedBlock> Rebuild(string text, IReadOnlyList<ToolCallPart> calls)
    {
        var blocks = new List<ReplayedBlock>(calls.Count + 1);
        if (text.Length > 0)
        {
            blocks.Add(new ReplayedBlock(Json(w =>
            {
                w.WriteString("type", AnthropicBlocks.Text);
                w.WriteString("text", text);
            }), false));
        }
        foreach (var call in calls)
        {
            blocks.Add(new ReplayedBlock(Json(w =>
            {
                w.WriteString("type", AnthropicBlocks.ToolUse);
                w.WriteString("id", call.Id);
                w.WriteString("name", call.Name);
                w.WritePropertyName("input");
                AnthropicBlocks.InputObject(call.ArgumentsJson).WriteTo(w);
            }), false));
        }
        return blocks;
    }

    /// <summary>A compact JSON object written by <paramref name="body"/>.</summary>
    public static string Json(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = AnthropicBlocks.Json.Encoder }))
        {
            json.WriteStartObject();
            body(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
