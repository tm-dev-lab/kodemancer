using System.Text.Json;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;

namespace Kodemancer.Core.Binding;

/// <summary>
/// Reads the model config the CLI (M1-13) loads from a file. Shape (unknown fields ignored):
/// <code>
/// {
///   "connections": [
///     { "id": "claude", "protocol": "anthropic", "keyRef": "env:ANTHROPIC_API_KEY", "thinking": "adaptive" },
///     { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "keyRef": "env:OPENAI_API_KEY" },
///     { "id": "local", "protocol": "chat", "baseUrl": "http://localhost:11434/v1", "catalogProvider": "ollama", "lab": "qwen" }
///   ],
///   "tiers": {
///     "deep": { "connection": "claude", "model": "claude-opus-4-5", "effort": "high" },
///     "standard": { "connection": "openai", "model": "gpt-5", "effort": "medium" },
///     "fast": { "connection": "local", "model": "qwen2.5-coder:32b" }
///   },
///   "review": { "tier": "standard", "requireDifferentLab": true, "fallbacks": ["deep"] }
/// }
/// </code>
/// Protocols: <c>chat</c>, <c>responses</c>, <c>anthropic</c>, <c>gemini</c>. A key is never in the file: only a
/// reference (<c>env:NAME</c> or <c>credman:NAME</c>); anything else is rejected so a pasted key fails loudly.
/// An optional connection <c>lab</c> is normalized to the canonical set (<see cref="ModelLabs"/>; <c>qwen</c> becomes
/// <c>alibaba</c>); a value outside it is <c>lab_invalid</c> naming the connection.
/// </summary>
public static class ModelConfigLoader
{
    public static Result<ModelConfig, BindingError> Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json ?? string.Empty, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return new BindingError("invalid_json");
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new BindingError("root_not_object");
            }
            var connections = ReadConnections(root);
            if (!connections.TryGetValue(out var list))
            {
                return connections.Error;
            }
            var tiers = ReadTiers(root, list);
            if (!tiers.TryGetValue(out var bound))
            {
                return tiers.Error;
            }
            var review = ReadReview(root);
            if (!review.TryGetValue(out var reviewBinding))
            {
                return review.Error;
            }
            return new ModelConfig(new(list), bound, reviewBinding);
        }
    }

    private static Result<List<ConnectionConfig>, BindingError> ReadConnections(JsonElement root)
    {
        var list = new List<ConnectionConfig>();
        if (!root.TryGetProperty("connections", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return new BindingError("connections_missing");
        }
        foreach (var c in array.EnumerateArray())
        {
            var id = Text(c, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                return new BindingError("connection_missing_id");
            }
            if (list.Any(x => x.Id == id))
            {
                return new BindingError("duplicate_connection", id);
            }
            if (Protocol(Text(c, "protocol")) is not { } protocol)
            {
                return new BindingError("unknown_protocol", id);
            }
            var keyRef = Text(c, "keyRef");
            if (keyRef is not null && !ValidKeyRef(keyRef))
            {
                return new BindingError("invalid_key_ref", id); // the value is never echoed
            }
            var thinking = AnthropicThinkingStyle.Adaptive;
            if (Text(c, "thinking") is { } style && (!Enum.TryParse(style, ignoreCase: true, out thinking) || !Enum.IsDefined(thinking)))
            {
                return new BindingError("invalid_thinking", id);
            }
            string? lab = null;
            if (Text(c, "lab") is { } labText)
            {
                lab = ModelLabs.Normalize(labText);
                if (lab is null)
                {
                    return new BindingError("lab_invalid", id); // names the connection; the raw value is never echoed
                }
            }
            list.Add(new ConnectionConfig(id, protocol, Text(c, "baseUrl"), keyRef)
            {
                CatalogProvider = Text(c, "catalogProvider"),
                Lab = lab,
                Thinking = thinking,
            });
        }
        return list;
    }

    private static Result<Dictionary<Tier, TierBinding>, BindingError> ReadTiers(JsonElement root, List<ConnectionConfig> connections)
    {
        var tiers = new Dictionary<Tier, TierBinding>();
        if (!root.TryGetProperty("tiers", out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return new BindingError("tiers_missing");
        }
        foreach (var entry in obj.EnumerateObject())
        {
            if (TierName(entry.Name) is not { } tier)
            {
                return new BindingError("unknown_tier", entry.Name);
            }
            var connection = Text(entry.Value, "connection");
            if (connection is null || connections.All(c => c.Id != connection))
            {
                return new BindingError("tier_unknown_connection", entry.Name);
            }
            var model = Text(entry.Value, "model");
            if (string.IsNullOrWhiteSpace(model))
            {
                return new BindingError("tier_missing_model", entry.Name);
            }
            Effort? effort = null;
            if (Text(entry.Value, "effort") is { } e)
            {
                if (!Enum.TryParse<Effort>(e, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                {
                    return new BindingError("invalid_effort", entry.Name);
                }
                effort = parsed;
            }
            tiers[tier] = new TierBinding(connection, model, effort);
        }
        return tiers;
    }

    private static Result<ReviewBinding, BindingError> ReadReview(JsonElement root)
    {
        if (!root.TryGetProperty("review", out var r) || r.ValueKind != JsonValueKind.Object)
        {
            return ReviewBinding.Default;
        }
        var tier = Tier.Standard;
        if (Text(r, "tier") is { } name)
        {
            if (TierName(name) is not { } parsed)
            {
                return new BindingError("review_unknown_tier", name);
            }
            tier = parsed;
        }
        var fallbacks = new List<Tier>();
        if (r.TryGetProperty("fallbacks", out var f) && f.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in f.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || TierName(item.GetString()!) is not { } t)
                {
                    return new BindingError("review_unknown_tier");
                }
                fallbacks.Add(t);
            }
        }
        var different = r.TryGetProperty("requireDifferentLab", out var d) && d.ValueKind == JsonValueKind.True;
        return new ReviewBinding(tier, different, new(fallbacks));
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static ProtocolFamily? Protocol(string? name) => name?.ToLowerInvariant() switch
    {
        "chat" => ProtocolFamily.ChatCompletions,
        "responses" => ProtocolFamily.OpenAIResponses,
        "anthropic" => ProtocolFamily.AnthropicMessages,
        "gemini" => ProtocolFamily.Gemini,
        _ => null,
    };

    private static Tier? TierName(string name) => name.ToLowerInvariant() switch
    {
        "deep" => Tier.Deep,
        "standard" => Tier.Standard,
        "fast" => Tier.Fast,
        _ => null,
    };

    /// <summary><c>env:NAME</c> or <c>credman:NAME</c>, NAME of letters, digits, <c>_ . -</c> (1..128 chars).</summary>
    public static bool ValidKeyRef(string keyRef)
    {
        var colon = keyRef.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return false;
        }
        var scheme = keyRef[..colon];
        var name = keyRef[(colon + 1)..];
        return scheme is "env" or "credman"
            && name.Length is > 0 and <= 128
            && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-');
    }
}
