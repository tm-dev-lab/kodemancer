namespace Kodemancer.Core.Models;

/// <summary>Reasoning effort: exactly three levels; "none" is a null effort (PRV-003).</summary>
public enum Effort
{
    Low,
    Medium,
    High,
}

/// <summary>Wire protocol family of a connection (PRV-004, BLUEPRINT section 3).</summary>
public enum ProtocolFamily
{
    AnthropicMessages,
    OpenAIResponses,
    /// <summary>OpenAI-compatible Chat Completions (OpenRouter, Ollama, DeepSeek...).</summary>
    ChatCompletions,
    Gemini,
}

/// <summary>The canonical request every adapter maps from (PRV-002).</summary>
public sealed record ModelRequest(string Model, EquatableList<ChatMessage> Messages)
{
    public EquatableList<ToolDefinition> Tools { get; init; } = new([]);

    /// <summary>Null means the reasoning field is omitted entirely (PRV-003).</summary>
    public Effort? Effort { get; init; }

    public int? MaxOutputTokens { get; init; }

    public bool ResponseJson { get; init; }

    public bool WebSearch { get; init; }

    public int? WebSearchMaxUses { get; init; }

    /// <summary>Prompt-cache key hint (PRV-002); adapters that ignore it leave the body unchanged.</summary>
    public string? CacheKey { get; init; }
}

/// <summary>Why a single model turn stopped (PRV-002 finish_reason).</summary>
public enum StopReason
{
    EndTurn,
    MaxTokens,
    ToolCalls,
    ContentFilter,
    Other,
}

/// <summary>The canonical response (PRV-002). Identical whether or not streaming was used (PRV-001).</summary>
public sealed record ModelResponse(ChatMessage Message, StopReason StopReason, Usage? Usage)
{
    /// <summary>True when effort was dropped by the relax ladder.</summary>
    public bool FallbackUsed { get; init; }

    /// <summary>PRV-025: true when the requested web search was dropped by the relax ladder (to none).</summary>
    public bool WebSearchRejected { get; init; }

    public int WebSearchCalls { get; init; }
}
