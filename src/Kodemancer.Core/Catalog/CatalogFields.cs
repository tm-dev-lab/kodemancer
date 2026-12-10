using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Catalog;

/// <summary>An optional catalog field: absent (null, fine), present and valid, or present and bad.</summary>
internal readonly record struct Field<T>(T? Value, bool IsBad);

/// <summary>Tolerant readers for models.dev-shaped entries: wrong types are "bad", missing fields are null.</summary>
internal static class CatalogFields
{
    public static string? String(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Bool(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static JsonElement Object(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    public static Field<int?> PositiveInt(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return new(null, false);
        }
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var n) || n < 0)
        {
            return new(null, true);
        }
        return new(n == 0 ? null : (int)Math.Min(n, int.MaxValue), false);
    }

    private static Field<decimal?> Price(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return new(null, false);
        }
        return v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) && d >= 0 ? new(d, false) : new(null, true);
    }

    /// <summary>models.dev <c>cost</c>: input, output, cache_read, cache_write, reasoning (USD per MTok).</summary>
    public static Field<ModelPricing> Pricing(JsonElement cost)
    {
        if (cost.ValueKind != JsonValueKind.Object)
        {
            return new(null, false);
        }
        var input = Price(cost, "input");
        var output = Price(cost, "output");
        var read = Price(cost, "cache_read");
        var write = Price(cost, "cache_write");
        var reasoning = Price(cost, "reasoning");
        if (input.IsBad || output.IsBad || read.IsBad || write.IsBad || reasoning.IsBad)
        {
            return new(null, true);
        }
        if (input.Value is not { } i || output.Value is not { } o)
        {
            return new(null, false); // no usable price: the model is kept without pricing
        }
        var tier = ContextTierOf(cost);
        if (tier.IsBad)
        {
            return new(null, true);
        }
        return new(new ModelPricing(i, o, read.Value, write.Value, reasoning.Value, tier.Value), false);
    }

    /// <summary>
    /// The lowest <c>context</c> tier of <c>cost.tiers</c>, or null when absent. Other tier types are ignored;
    /// a malformed context tier is bad. With several context tiers only the lowest threshold is honoured
    /// (no snapshot model has more than one).
    /// </summary>
    private static Field<ContextTier> ContextTierOf(JsonElement cost)
    {
        if (!cost.TryGetProperty("tiers", out var tiers) || tiers.ValueKind == JsonValueKind.Null)
        {
            return new(null, false);
        }
        if (tiers.ValueKind != JsonValueKind.Array)
        {
            return new(null, true);
        }
        ContextTier? lowest = null;
        foreach (var t in tiers.EnumerateArray())
        {
            var kind = Object(t, "tier");
            if (String(kind, "type") != "context")
            {
                continue;
            }
            var size = PositiveInt(kind, "size");
            var pricing = Pricing(t);
            if (size.IsBad || size.Value is not { } threshold || pricing.IsBad || pricing.Value is not { } p)
            {
                return new(null, true);
            }
            if (lowest is null || threshold < lowest.ContextTokens)
            {
                lowest = new ContextTier(threshold, p);
            }
        }
        return new(lowest, false);
    }

    public static IReadOnlyList<string> InputModalities(JsonElement model) => Modalities(model, "input");

    public static IReadOnlyList<string> OutputModalities(JsonElement model) => Modalities(model, "output");

    private static List<string> Modalities(JsonElement model, string side)
    {
        var modalities = Object(model, "modalities");
        if (modalities.ValueKind != JsonValueKind.Object || !modalities.TryGetProperty(side, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        return list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
    }

    /// <summary>PRV-070: a non-empty id of at most 200 chars, no control chars, no URL.</summary>
    public static bool ValidId(string id) =>
        id.Length is > 0 and <= 200
        && !id.Any(char.IsControl)
        && !id.Contains("://", StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(id);

    /// <summary>The wire family of a provider: by known id, else by its models.dev <c>npm</c> package, else Chat.</summary>
    public static ProtocolFamily Family(string provider, string? npm) => (provider, npm) switch
    {
        ("anthropic", _) or (_, "@ai-sdk/anthropic") => ProtocolFamily.AnthropicMessages,
        ("openai", _) or (_, "@ai-sdk/openai") => ProtocolFamily.OpenAIResponses,
        ("google", _) or (_, "@ai-sdk/google") => ProtocolFamily.Gemini,
        _ => ProtocolFamily.ChatCompletions,
    };
}
