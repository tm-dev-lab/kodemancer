using System.Buffers;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// Writes the Messages request body (PRV-036..PRV-039, PRV-041..PRV-043, PRV-063). Fields in order:
/// model, max_tokens, system, messages, tools, thinking, output_config, stream. No temperature and no
/// tool_choice (the canonical request has neither, and current models reject forced tool choice).
/// Cache breakpoints (PRV-063, at most 4, the API limit; three used): the last system block, the last
/// tool, the last block of the last user message. The system and tool anchors never move within a
/// session, and the history before the last user message is written byte-identically on every step, so
/// the cached prefix stays stable (LTP-030).
/// </summary>
public static class AnthropicRequestWriter
{
    /// <summary>
    /// PRV-042: the dynamic-filtering web search tool (current models; M1-12 owns the downgrade ladder). The
    /// rulebook names <c>web_search_20260209</c>; Anthropic's current API reference names this version for
    /// Claude 4.6 and later (Decision Log, M1-10 review round 1).
    /// </summary>
    public const string WebSearchType = "web_search_20260318";

    /// <summary>PRV-037: the description of a tool declared only because the history used it.</summary>
    public const string HistoryToolDescription = "tool used earlier in this conversation; do not call now";

    /// <summary>The thinking and output settings of one request (PRV-003, PRV-038, PRV-039).</summary>
    public sealed record Settings(int MaxTokens, AnthropicThinkingStyle Thinking, bool Stream)
    {
        /// <summary>PRV-039 step 3: false drops <c>display</c> from adaptive thinking.</summary>
        public bool Display { get; init; } = true;

        /// <summary>PRV-039 step 7: false drops <c>output_config</c>.</summary>
        public bool OutputConfig { get; init; } = true;

        /// <summary>PRV-042: the web search tool type (the ladder steps it down to basic, then null for none).</summary>
        public string? SearchType { get; init; } = WebSearchType;
    }

    public static Result<byte[], ProviderError> Write(ModelRequest request, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        var jsonHint = request.ResponseJson && !MentionsJson(request.Messages);
        var conversation = AnthropicMessagesWriter.Build(request.Messages, jsonHint);
        if (!conversation.TryGetValue(out var wire))
        {
            return conversation.Error;
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = AnthropicBlocks.Json.Encoder }))
        {
            json.WriteStartObject();
            json.WriteString("model", request.Model);
            json.WriteNumber("max_tokens", settings.MaxTokens); // PRV-038: mandatory.
            WriteSystem(json, request.Messages);
            json.WriteStartArray("messages");
            foreach (var message in wire.Messages)
            {
                json.WriteRawValue(AnthropicMessagesWriter.Json(message));
            }
            json.WriteEndArray();
            WriteTools(json, request, wire.UsedTools, settings.SearchType);
            if (request.Effort is { } effort)
            {
                WriteThinking(json, effort, settings, wire.ThinkingOff);
            }
            if (settings.Stream)
            {
                json.WriteBoolean("stream", true);
            }
            json.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// PRV-039 step 6: the budget for an effort (low 2048, medium 8192, high 16384), then
    /// <c>min(want, max_tokens / 2)</c>, at least 1024 and below <c>max_tokens</c>; null means thinking off.
    /// </summary>
    public static int? Budget(Effort effort, int maxTokens)
    {
        var want = effort switch
        {
            Effort.Low => 2048,
            Effort.Medium => 8192,
            _ => 16384,
        };
        var budget = Math.Min(want, maxTokens / 2);
        return budget >= 1024 && budget < maxTokens ? budget : null;
    }

    // PRV-003/PRV-039: adaptive thinking with a visible summary, or a budget; the effort goes to output_config.
    // PRV-060: without thinking when the tool-pending turn lost its thinking; the effort still goes.
    private static void WriteThinking(Utf8JsonWriter json, Effort effort, Settings settings, bool thinkingOff)
    {
        // The API's 400 for a tool-pending assistant turn without a thinking block names this way out.
        if (thinkingOff || settings.Thinking == AnthropicThinkingStyle.Off)
        {
            WriteEffort(json, effort, settings);
            return;
        }
        if (settings.Thinking == AnthropicThinkingStyle.Adaptive)
        {
            json.WriteStartObject("thinking");
            json.WriteString("type", "adaptive");
            if (settings.Display)
            {
                json.WriteString("display", "summarized");
            }
            json.WriteEndObject();
        }
        else if (Budget(effort, settings.MaxTokens) is { } budget)
        {
            json.WriteStartObject("thinking");
            json.WriteString("type", "enabled");
            json.WriteNumber("budget_tokens", budget);
            json.WriteEndObject();
        }
        WriteEffort(json, effort, settings);
    }

    private static void WriteEffort(Utf8JsonWriter json, Effort effort, Settings settings)
    {
        if (!settings.OutputConfig)
        {
            return;
        }
        json.WriteStartObject("output_config");
        json.WriteString("effort", ChatRequestWriter.EffortText(effort));
        json.WriteEndObject();
    }

    // PRV-036: one text block per non-empty system message; PRV-063 anchor 1 on the last.
    private static void WriteSystem(Utf8JsonWriter json, IEnumerable<ChatMessage> messages)
    {
        var system = messages.Where(m => m.Role == MessageRole.System).Select(m => m.Text).Where(t => t.Length > 0).ToArray();
        if (system.Length == 0)
        {
            return;
        }
        json.WriteStartArray("system");
        for (var i = 0; i < system.Length; i++)
        {
            var block = AnthropicMessagesWriter.TextBlock(system[i]);
            json.WriteRawValue(i == system.Length - 1 ? AnthropicBlocks.WithCacheControl(block) : block);
        }
        json.WriteEndArray();
    }

    // PRV-036 tools {name, description, input_schema}; PRV-042 web search at tools[0]; PRV-037 history-only
    // tools when none is declared; PRV-063 anchor 2 on the last tool.
    private static void WriteTools(Utf8JsonWriter json, ModelRequest request, IReadOnlyList<string> usedTools, string? searchType)
    {
        var tools = new List<string>();
        var maxUses = request.WebSearchMaxUses;
        if (request.WebSearch && maxUses is not 0 && searchType is not null)
        {
            tools.Add(AnthropicReplay.Json(w =>
            {
                w.WriteString("type", searchType);
                w.WriteString("name", "web_search");
                if (maxUses is { } uses)
                {
                    w.WriteNumber("max_uses", uses);
                }
            }));
        }
        foreach (var tool in request.Tools)
        {
            tools.Add(AnthropicReplay.Json(w =>
            {
                w.WriteString("name", tool.Name);
                w.WriteString("description", tool.Description);
                w.WritePropertyName("input_schema");
                tool.ParametersSchema.WriteTo(w);
            }));
        }
        if (request.Tools.Count == 0)
        {
            foreach (var name in usedTools)
            {
                tools.Add(AnthropicReplay.Json(w =>
                {
                    w.WriteString("name", name);
                    w.WriteString("description", HistoryToolDescription);
                    w.WriteStartObject("input_schema");
                    w.WriteString("type", "object");
                    w.WriteEndObject();
                }));
            }
        }
        if (tools.Count == 0)
        {
            return;
        }
        json.WriteStartArray("tools");
        for (var i = 0; i < tools.Count; i++)
        {
            json.WriteRawValue(i == tools.Count - 1 ? AnthropicBlocks.WithCacheControl(tools[i]) : tools[i]);
        }
        json.WriteEndArray();
    }

    /// <summary>PRV-041: does any message, system included, say "json" (case-insensitive)?</summary>
    private static bool MentionsJson(IEnumerable<ChatMessage> messages) =>
        messages.Any(m => m.Parts.Any(p => p switch
        {
            TextPart t => Has(t.Text),
            ToolResultPart r => Has(r.Content),
            _ => false,
        }));

    private static bool Has(string text) => text.Contains("json", StringComparison.OrdinalIgnoreCase);
}
