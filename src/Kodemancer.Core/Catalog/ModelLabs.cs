namespace Kodemancer.Core.Catalog;

/// <summary>
/// The fixed set of canonical model labs for the cross-provider review rule (BLUEPRINT section 5), with the
/// aliases routers and vendors use for them. A lab is never derived from a provider id or a router prefix:
/// it comes from the catalog entry or from an explicit connection <c>lab</c>, both normalized here.
/// </summary>
public static class ModelLabs
{
    private static readonly HashSet<string> Canonical = new(
        ["openai", "anthropic", "google", "deepseek", "alibaba", "mistral", "xai", "meta", "moonshot", "zhipu"],
        StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["qwen"] = "alibaba",
        ["x-ai"] = "xai",
        ["mistralai"] = "mistral",
        ["gemini"] = "google",
        ["meta-llama"] = "meta",
        ["moonshotai"] = "moonshot",
        ["kimi"] = "moonshot",
        ["zhipuai"] = "zhipu",
        ["z-ai"] = "zhipu",
    };

    /// <summary>The canonical lab for <paramref name="value"/> (trimmed, any case, aliases folded); null when outside the set.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var key = value.Trim().ToLowerInvariant();
        if (Canonical.Contains(key))
        {
            return key;
        }
        return Aliases.GetValueOrDefault(key);
    }
}
