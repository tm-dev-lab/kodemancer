namespace Kodemancer.Testing.Repos;

/// <summary>
/// M3-28: the AI services of a scene that builds with the held model (<c>--runs hold</c>): every role bound (the review on a
/// different lab), so the run composes and reaches its first model call, which holds. No key is real; no provider is called.
/// </summary>
public static class SceneRuns
{
    public const string Config = """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic", "lab": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "lab": "openai" }
          ],
          "tiers": {
            "deep": { "connection": "claude", "model": "claude-opus-4-5" },
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true, "fallbacks": ["standard"] }
        }
        """;
}
