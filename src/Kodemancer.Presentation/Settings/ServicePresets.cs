using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// One tile of "Add an AI service" (gap2/SettingsConnection, owner-approved proposal): who people know the service as, and
/// what it pre-fills (protocol, address, whether it takes a key, where to get one). Not a model list: the models come from the
/// catalog and the connection (BLUEPRINT principle 8).
/// </summary>
/// <param name="Key">A stable word for the harness and the tests (<c>openrouter</c>).</param>
/// <param name="Family">The models people know it by ("Claude"); null when it has none of its own.</param>
/// <param name="Hint">The tile's second line.</param>
/// <param name="KeySite">The site in "Get one at …" and its address; null when no key is needed or no site is known.</param>
public sealed record ServicePreset(string Key, string Name, string? Family, string Hint, ProtocolFamily Protocol, string? Address,
    bool NeedsKey, string? KeySite, string? KeyUrl, string SuggestedId)
{
    /// <summary>The tile's name for Narrator: a GridView item reads its item's text (a panel in the template has no peer).</summary>
    public override string ToString() => Name;

    /// <summary>"Other" opens the advanced section at once: its address is the person's.</summary>
    public bool AsksAddress => Address is null;
}

/// <summary>The six tiles, and the names a configured connection is shown with.</summary>
public static class ServicePresets
{
    public static IReadOnlyList<ServicePreset> All { get; } =
    [
        new("anthropic", "Anthropic", "Claude", "Claude", ProtocolFamily.AnthropicMessages, null, true, "console.anthropic.com",
            "https://console.anthropic.com/settings/keys", "anthropic"),
        new("openai", "OpenAI", "GPT", "GPT", ProtocolFamily.OpenAIResponses, "https://api.openai.com/v1", true, "platform.openai.com",
            "https://platform.openai.com/api-keys", "openai"),
        new("google", "Google", "Gemini", "Gemini", ProtocolFamily.Gemini, null, true, "aistudio.google.com",
            "https://aistudio.google.com/apikey", "google"),
        new("openrouter", "OpenRouter", null, "many models", ProtocolFamily.ChatCompletions, "https://openrouter.ai/api/v1", true, "openrouter.ai",
            "https://openrouter.ai/keys", "openrouter"),
        new("local", "On this PC", null, "Ollama, LM Studio", ProtocolFamily.ChatCompletions, "http://localhost:11434/v1", false, null, null, "local"),
        new("other", "Other", null, "any compatible address", ProtocolFamily.ChatCompletions, null, true, null, null, "other"),
    ];

    public static ServicePreset? Find(string key) => All.FirstOrDefault(p => p.Key == key);

    /// <summary>The protocols in the add form's Advanced section, in the order people meet them.</summary>
    public static IReadOnlyList<ProtocolFamily> Protocols { get; } =
        [ProtocolFamily.ChatCompletions, ProtocolFamily.AnthropicMessages, ProtocolFamily.OpenAIResponses, ProtocolFamily.Gemini];

    /// <summary>The same protocols as the add form's picker shows them ("Chat Completions").</summary>
    public static IReadOnlyList<ProtocolChoice> ProtocolChoices { get; } = [.. Protocols.Select(p => new ProtocolChoice(p))];

    /// <summary>
    /// How a configured connection is named for people ("Anthropic", "Ollama on this PC"), by its catalog provider (explicit
    /// or inferred from protocol and host); the connection's own id otherwise.
    /// </summary>
    public static (string Name, string? Family) NameOf(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return TierResolver.CatalogProvider(connection) switch
        {
            "anthropic" => ("Anthropic", "Claude"),
            "openai" => ("OpenAI", "GPT"),
            "google" => ("Google", "Gemini"),
            "openrouter" => ("OpenRouter", null),
            "deepseek" => ("DeepSeek", null),
            "ollama" => ("Ollama on this PC", null),
            _ => (connection.Id, null),
        };
    }
}

/// <summary>A protocol in the add form's picker, named for people.</summary>
public sealed record ProtocolChoice(ProtocolFamily Family)
{
    public string Name => SettingsText.ProtocolName(Family);

    public override string ToString() => Name;
}
