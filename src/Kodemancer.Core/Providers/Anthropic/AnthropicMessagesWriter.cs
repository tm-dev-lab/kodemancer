using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>A block of a wire message: its compact JSON and what the writer must know about it.</summary>
internal sealed record WireBlock(string Raw, bool IsToolResult);

/// <summary>A <c>user</c> or <c>assistant</c> wire message.</summary>
internal sealed record WireMessage(string Role, List<WireBlock> Blocks);

/// <summary>
/// The <c>messages</c> of a request plus the tool names its history uses (PRV-037).
/// <paramref name="ThinkingOff"/>: the request must go without <c>thinking</c> (see
/// <see cref="AnthropicMessagesWriter.Build"/>).
/// </summary>
internal sealed record WireConversation(IReadOnlyList<WireMessage> Messages, IReadOnlyList<string> UsedTools, bool ThinkingOff);

/// <summary>
/// Builds the <c>messages</c> array (PRV-036, PRV-040, PRV-041, PRV-057..PRV-060, PRV-063):
/// <list type="bullet">
/// <item>system messages are skipped (they are the top-level <c>system</c>);</item>
/// <item>tool results are <c>{type:"tool_result", tool_use_id, content?, is_error?}</c> blocks in a user
/// message, <c>content</c> omitted when empty; within each user message they come before any other block
/// (stable sort);</item>
/// <item>images are <c>{type:"image", source:{type:"base64", media_type, data}}</c> (or a <c>url</c> source),
/// user messages only; empty text blocks are dropped, and a message left without blocks is skipped;</item>
/// <item>consecutive messages with the same role are merged into one;</item>
/// <item>signed reasoning stays valid as a whole (see <see cref="Build"/>);</item>
/// <item>the last block of the last user message carries the cache breakpoint (PRV-063).</item>
/// </list>
/// Fails locally, before sending, on a tool result without a call id (PRV-057) or whose call is not
/// earlier in the history, a call without an id, or an image outside a user message.
/// </summary>
internal static class AnthropicMessagesWriter
{
    /// <summary>PRV-041: the hint appended as a user text block when no message mentions "json".</summary>
    public const string JsonHint = "Respond in JSON.";

    /// <summary>
    /// Thinking validity (PRV-060, LTP-027; the API checks that a signed block's prefix is unchanged and that
    /// blocks are removed only as a leading run, a trailing run or all of them): when an assistant turn
    /// goes back without the reasoning it may have had (<see cref="ReplayedTurn.Breaks"/>), every turn
    /// before it also goes without its thinking, so the removed blocks are always a leading run. The rule
    /// depends only on the history, so between prefix changes the bytes it produces stay stable (LTP-030).
    /// With thinking on, the API also requires the assistant turn of the tool loop in progress (the last one,
    /// followed by its tool results) to start with a thinking block. When that turn is a break (rebuilt,
    /// stored by another provider, or with a rewritten input) it has none, so the conversation reports
    /// <see cref="WireConversation.ThinkingOff"/> and the request goes without <c>thinking</c> (PRV-060).
    /// A turn whose model simply did not think is not a break and keeps thinking on.
    /// </summary>
    public static Result<WireConversation, ProviderError> Build(IReadOnlyList<ChatMessage> messages, bool jsonHint)
    {
        var turns = new List<(string Role, List<WireBlock> Blocks, ReplayedTurn? Assistant)>(messages.Count);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var usedTools = new List<string>();
        foreach (var message in messages)
        {
            switch (message.Role)
            {
                case MessageRole.System:
                    break;
                case MessageRole.User:
                    turns.Add(("user", UserBlocks(message), null));
                    break;
                case MessageRole.Assistant:
                    if (message.Parts.OfType<ImagePart>().Any())
                    {
                        return new ProviderError.InvalidConfig("image_outside_user_message");
                    }
                    var replay = AnthropicReplay.Turn(message);
                    if (!replay.TryGetValue(out var turn))
                    {
                        return replay.Error;
                    }
                    foreach (var call in message.ToolCalls)
                    {
                        declared.Add(call.Id);
                        if (!usedTools.Contains(call.Name, StringComparer.Ordinal))
                        {
                            usedTools.Add(call.Name);
                        }
                    }
                    turns.Add(("assistant", [], turn));
                    break;
                case MessageRole.Tool:
                    var results = ToolResults(message, declared);
                    if (!results.TryGetValue(out var blocks))
                    {
                        return results.Error;
                    }
                    turns.Add(("user", blocks, null));
                    break;
                default:
                    return new ProviderError.InvalidConfig("unknown_role");
            }
        }
        var lastBreak = turns.FindLastIndex(t => t.Assistant is { Breaks: true });
        var lastAssistant = turns.FindLastIndex(t => t.Assistant is not null);
        var thinkingOff = lastAssistant >= 0 && lastAssistant == lastBreak
            && turns.Skip(lastAssistant + 1).Any(t => t.Blocks.Any(b => b.IsToolResult));
        for (var i = 0; i < turns.Count; i++)
        {
            if (turns[i].Assistant is { } turn)
            {
                var kept = i < lastBreak ? turn.WithoutReasoning() : turn;
                turns[i].Blocks.AddRange(kept.Blocks.Select(b => new WireBlock(b.Raw, false)));
            }
        }
        var wire = Merge(turns.Where(t => t.Blocks.Count > 0).Select(t => new WireMessage(t.Role, t.Blocks)));
        if (jsonHint)
        {
            AddHint(wire);
        }
        MarkCache(wire);
        return new WireConversation(wire, usedTools, thinkingOff);
    }

    /// <summary>Writes one wire message as compact JSON.</summary>
    public static string Json(WireMessage message)
    {
        var text = new StringBuilder();
        text.Append("{\"role\":\"").Append(message.Role).Append("\",\"content\":[");
        text.AppendJoin(',', message.Blocks.Select(b => b.Raw));
        text.Append("]}");
        return text.ToString();
    }

    private static List<WireBlock> UserBlocks(ChatMessage message)
    {
        var blocks = new List<WireBlock>(message.Parts.Count);
        foreach (var part in message.Parts)
        {
            switch (part)
            {
                case TextPart { Text.Length: > 0 } text:
                    blocks.Add(new WireBlock(TextBlock(text.Text), false));
                    break;
                case ImagePart image:
                    blocks.Add(new WireBlock(ImageBlock(image), false));
                    break;
                default:
                    break; // Empty text and parts with no place in a user message.
            }
        }
        return blocks;
    }

    public static string TextBlock(string text) => AnthropicReplay.Json(w =>
    {
        w.WriteString("type", AnthropicBlocks.Text);
        w.WriteString("text", text);
    });

    private static string ImageBlock(ImagePart image) => AnthropicReplay.Json(w =>
    {
        w.WriteString("type", "image");
        w.WriteStartObject("source");
        if (image.Data is { } data)
        {
            w.WriteString("type", "base64");
            w.WriteString("media_type", image.MediaType);
            w.WriteString("data", Convert.ToBase64String(data.Span));
        }
        else
        {
            w.WriteString("type", "url");
            w.WriteString("url", image.Url!.AbsoluteUri);
        }
        w.WriteEndObject();
    });

    // PRV-036, PRV-057: each result answers a call declared earlier in the history.
    private static Result<List<WireBlock>, ProviderError> ToolResults(ChatMessage message, HashSet<string> declared)
    {
        var results = message.Parts.OfType<ToolResultPart>().ToArray();
        if (results.Length == 0 || message.Parts.OfType<ImagePart>().Any())
        {
            return new ProviderError.InvalidConfig(results.Length == 0 ? "tool_message_without_result" : "image_outside_user_message");
        }
        var blocks = new List<WireBlock>(results.Length);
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
            blocks.Add(new WireBlock(AnthropicReplay.Json(w =>
            {
                w.WriteString("type", AnthropicBlocks.ToolResult);
                w.WriteString("tool_use_id", result.CallId);
                if (result.Content.Length > 0)
                {
                    w.WriteString("content", result.Content);
                }
                if (result.IsError)
                {
                    w.WriteBoolean("is_error", true);
                }
            }), true));
        }
        return blocks;
    }

    // PRV-036: consecutive same-role messages become one; in a user message, tool results go first.
    private static List<WireMessage> Merge(IEnumerable<WireMessage> messages)
    {
        var merged = new List<WireMessage>();
        foreach (var message in messages)
        {
            if (merged.Count > 0 && merged[^1].Role == message.Role)
            {
                merged[^1].Blocks.AddRange(message.Blocks);
            }
            else
            {
                merged.Add(new WireMessage(message.Role, [.. message.Blocks]));
            }
        }
        foreach (var user in merged.Where(m => m.Role == "user"))
        {
            var ordered = user.Blocks.Where(b => b.IsToolResult).Concat(user.Blocks.Where(b => !b.IsToolResult)).ToList();
            user.Blocks.Clear();
            user.Blocks.AddRange(ordered);
        }
        return merged;
    }

    // PRV-041: the hint joins the last user message (a pause_turn continuation ends with the assistant,
    // and no user message may follow it, PRV-043); with no user message, one carries the hint alone.
    private static void AddHint(List<WireMessage> wire)
    {
        var hint = new WireBlock(TextBlock(JsonHint), false);
        if (wire.FindLast(m => m.Role == "user") is { } user)
        {
            user.Blocks.Add(hint);
        }
        else
        {
            wire.Add(new WireMessage("user", [hint]));
        }
    }

    // PRV-063 anchor 3: the last content block of the last user message.
    private static void MarkCache(List<WireMessage> wire)
    {
        if (wire.FindLast(m => m.Role == "user") is { Blocks.Count: > 0 } user)
        {
            user.Blocks[^1] = user.Blocks[^1] with { Raw = AnthropicBlocks.WithCacheControl(user.Blocks[^1].Raw) };
        }
    }
}
