using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;

namespace Kodemancer.Core.Tests.Binding;

public class ModelConfigLoaderTests
{
    internal const string Sample = """
        {
          // comments are allowed
          "connections": [
            { "id": "claude", "protocol": "anthropic", "thinking": "budget" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "keyRef": "credman:openai" },
            { "id": "local", "protocol": "chat", "baseUrl": "http://localhost:11434/v1", "lab": "qwen", "unknown": true }
          ],
          "tiers": {
            "deep": { "connection": "claude", "model": "claude-opus-4-5", "effort": "high" },
            "standard": { "connection": "openai", "model": "gpt-5", "effort": "medium" },
            "fast": { "connection": "local", "model": "qwen2.5-coder:32b" }
          },
          "review": { "tier": "standard", "requireDifferentLab": true, "fallbacks": ["deep"] }
        }
        """;

    [Fact]
    public void Parse_Sample_ReadsConnectionsTiersAndReview()
    {
        var config = ModelConfigLoader.Parse(Sample).Value;

        Assert.Equal(3, config.Connections.Count);
        var claude = config.Connection("claude")!;
        Assert.Equal(ProtocolFamily.AnthropicMessages, claude.Protocol);
        Assert.Equal(AnthropicThinkingStyle.Budget, claude.Thinking);
        Assert.Equal("credman:Kodemancer/claude", claude.KeyRef); // M1-19: no keyRef means the default target
        Assert.Equal(new TierBinding("claude", "claude-opus-4-5", Effort.High), config.Tiers[Tier.Deep]);
        Assert.Null(config.Tiers[Tier.Fast].Effort);
        Assert.Equal(Tier.Standard, config.Review.Tier);
        Assert.True(config.Review.RequireDifferentLab);
        Assert.Equal([Tier.Deep], config.Review.Fallbacks);
    }

    [Theory]
    [InlineData("{", "invalid_json")]
    [InlineData("[]", "root_not_object")]
    [InlineData("""{"tiers":{}}""", "connections_missing")]
    [InlineData("""{"connections":[{"protocol":"chat"}],"tiers":{}}""", "connection_missing_id")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"},{"id":"a","protocol":"chat"}],"tiers":{}}""", "duplicate_connection")]
    [InlineData("""{"connections":[{"id":"a","protocol":"grpc"}],"tiers":{}}""", "unknown_protocol")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat","keyRef":"sk-abc123"}],"tiers":{}}""", "invalid_key_ref")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}]}""", "tiers_missing")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}],"tiers":{"huge":{"connection":"a","model":"m"}}}""", "unknown_tier")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}],"tiers":{"fast":{"connection":"b","model":"m"}}}""", "tier_unknown_connection")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}],"tiers":{"fast":{"connection":"a"}}}""", "tier_missing_model")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}],"tiers":{"fast":{"connection":"a","model":"m","effort":"max"}}}""", "invalid_effort")]
    [InlineData("""{"connections":[{"id":"a","protocol":"chat"}],"tiers":{},"review":{"tier":"huge"}}""", "review_unknown_tier")]
    public void Parse_InvalidConfig_ReturnsTypedError(string json, string code)
    {
        var result = ModelConfigLoader.Parse(json);

        Assert.Equal(code, result.Error.Code);
    }

    [Fact]
    public void Parse_PastedKey_IsRejectedWithoutEchoingIt()
    {
        var key = "sk-" + "live-abcdef";
        var result = ModelConfigLoader.Parse($$$"""{"connections":[{"id":"a","protocol":"chat","keyRef":"{{{key}}}"}],"tiers":{}}""");

        Assert.Equal(new BindingError("invalid_key_ref", "a"), result.Error);
    }

    [Fact]
    public void Parse_EnvKeyRef_IsKeyEnvRemovedNamingTheConnectionOnly_M119()
    {
        var result = ModelConfigLoader.Parse("""{"connections":[{"id":"router","protocol":"chat","keyRef":"env:SECRET_VAR"}],"tiers":{}}""");

        Assert.Equal(new BindingError("key_env_removed", "router"), result.Error);
    }

    [Fact]
    public void Parse_KeyRefNoneAndExplicitTarget_AreKept_M119()
    {
        var config = ModelConfigLoader.Parse(
            """{"connections":[{"id":"local","protocol":"chat","keyRef":"none"},{"id":"b","protocol":"chat","keyRef":"credman:My.Target"}],"tiers":{}}""").Value;

        Assert.Null(config.Connection("local")!.KeyRef);
        Assert.Equal("credman:My.Target", config.Connection("b")!.KeyRef);
    }

    [Theory]
    [InlineData("Claude Opus")]
    [InlineData("openrouter:claude")]
    [InlineData("caf\u00e9 (eu)")]
    public void Parse_NoKeyRefIdOutsideKeyRefCharset_GetsTheDefaultTarget_M119(string id)
    {
        var json = $$$"""{"connections":[{"id":"{{{id}}}","protocol":"chat"}],"tiers":{}}""";

        var config = ModelConfigLoader.Parse(json).Value;

        Assert.Equal("credman:Kodemancer/" + id, config.Connections[0].KeyRef);
        Assert.Equal("credman:" + ModelConfigLoader.DefaultTarget(id), config.Connections[0].KeyRef);
    }

    [Fact]
    public void Parse_NoKeyRefLongIdWithinCredentialManagerLimit_GetsTheDefaultTarget_M119()
    {
        var id = new string('a', 200);

        var config = ModelConfigLoader.Parse($$$"""{"connections":[{"id":"{{{id}}}","protocol":"chat"}],"tiers":{}}""").Value;

        Assert.Equal("credman:Kodemancer/" + id, config.Connections[0].KeyRef);
    }

    [Theory]
    [InlineData(@"a\u0001b")]
    [InlineData(@"tab\there")]
    public void Parse_NoKeyRefIdWithControlCharacter_IsInvalidConnectionId_M119(string escapedId)
    {
        var result = ModelConfigLoader.Parse($$$"""{"connections":[{"id":"{{{escapedId}}}","protocol":"chat"}],"tiers":{}}""");

        Assert.Equal("invalid_connection_id", result.Error.Code);
        Assert.Equal(System.Text.RegularExpressions.Regex.Unescape(escapedId), result.Error.Subject);
    }

    [Fact]
    public void Parse_NoKeyRefIdOverCredentialManagerTargetLimit_IsInvalidConnectionId_M119()
    {
        var id = new string('a', ModelConfigLoader.MaxTargetChars - ModelConfigLoader.DefaultTarget(string.Empty).Length + 1);

        var result = ModelConfigLoader.Parse($$$"""{"connections":[{"id":"{{{id}}}","protocol":"chat"}],"tiers":{}}""");

        Assert.Equal(new BindingError("invalid_connection_id", id), result.Error);
    }

    [Fact]
    public void Parse_ExplicitKeyRefWithSpace_IsStillInvalidKeyRef_M119()
    {
        var result = ModelConfigLoader.Parse("""{"connections":[{"id":"Claude Opus","protocol":"chat","keyRef":"credman:My Target"}],"tiers":{}}""");

        Assert.Equal(new BindingError("invalid_key_ref", "Claude Opus"), result.Error);
    }

    [Theory]
    [InlineData("complex", Tier.Deep)]
    [InlineData("normal", Tier.Standard)]
    [InlineData("mechanical", Tier.Fast)]
    [InlineData("simple", Tier.Fast)]
    public void TierForTask_Tag_MapsToTier(string tag, Tier tier) => Assert.Equal(tier, ModelConfig.TierForTask(tag));

    [Fact]
    public void DefaultTier_Functions_FollowRpl012()
    {
        Assert.Equal(Tier.Deep, ModelConfig.DefaultTier(AgentFunction.Plan));
        Assert.Equal(Tier.Standard, ModelConfig.DefaultTier(AgentFunction.Execute));
        Assert.Equal(Tier.Standard, ModelConfig.DefaultTier(AgentFunction.Review));
        Assert.Equal(Tier.Fast, ModelConfig.DefaultTier(AgentFunction.Report));
    }

    [Theory]
    [InlineData("qwen", "alibaba")]
    [InlineData("X-AI", "xai")]
    [InlineData("mistralai", "mistral")]
    [InlineData("gemini", "google")]
    [InlineData("meta-llama", "meta")]
    [InlineData("anthropic", "anthropic")]
    public void Parse_ExplicitLab_IsNormalizedToTheCanonicalSet(string lab, string expected)
    {
        var json = $$$"""{"connections":[{"id":"a","protocol":"chat","baseUrl":"http://localhost:11434/v1","lab":"{{{lab}}}"}],"tiers":{}}""";

        Assert.Equal(expected, ModelConfigLoader.Parse(json).Value.Connection("a")!.Lab);
    }

    [Fact]
    public void Parse_LabOutsideTheCanonicalSet_IsLabInvalid()
    {
        var json = """{"connections":[{"id":"a","protocol":"chat","baseUrl":"https://x.test/v1","lab":"ollama"}],"tiers":{}}""";

        Assert.Equal(new BindingError("lab_invalid", "a"), ModelConfigLoader.Parse(json).Error);
    }
}
