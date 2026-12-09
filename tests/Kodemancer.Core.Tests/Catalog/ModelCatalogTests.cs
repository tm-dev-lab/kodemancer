using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Catalog;

public class ModelCatalogTests
{
    private const string Mixed = """
        {
          "acme": {
            "npm": "@ai-sdk/openai-compatible",
            "future_field": {"x": 1},
            "models": {
              "coder-1": { "id": "coder-1", "tool_call": true, "reasoning": true, "structured_output": true, "new_flag": "?",
                "modalities": { "input": ["text", "image"], "output": ["text"] },
                "cost": { "input": 2, "output": 8, "cache_read": 0.5, "cache_write": 2.5, "reasoning": 10 },
                "limit": { "context": 100000, "output": 16000 } },
              "chat-no-tools": { "id": "chat-no-tools", "tool_call": false, "limit": { "context": 8000, "output": 1000 } },
              "pixel-image-1": { "id": "pixel-image-1", "tool_call": true, "modalities": { "input": ["text"], "output": ["image"] } },
              "voice-out": { "id": "speaker", "tool_call": true, "modalities": { "input": ["text"], "output": ["audio"] } },
              "bad-limit": { "id": "bad-limit", "tool_call": true, "limit": { "context": "big" } },
              "bad-cost": { "id": "bad-cost", "tool_call": true, "cost": { "input": -1, "output": 1 } },
              "url-id": { "id": "https://evil.example/x", "tool_call": true },
              "not-object": 42,
              "free": { "id": "free", "tool_call": true, "limit": { "context": 4096 } }
            }
          },
          "broken-provider": 7,
          "anthropic": { "models": { "claude-x": { "id": "claude-x", "tool_call": true, "attachment": true, "limit": { "context": 200000, "output": 64000 } } } }
        }
        """;

    private static ModelCatalog Load() => ModelCatalog.Parse(Mixed).Value;

    [Fact]
    public void Parse_FullEntry_ReadsLimitsPricingCapabilitiesAndFamily()
    {
        var model = Load().Find("acme", "coder-1")!;

        Assert.Equal(ProtocolFamily.ChatCompletions, model.Family);
        Assert.Equal(100000, model.ContextWindow);
        Assert.Equal(16000, model.MaxOutputTokens);
        Assert.Equal(new ModelPricing(2, 8, 0.5m, 2.5m, 10), model.Pricing);
        Assert.Equal(new ModelCapabilities(Tools: true, Reasoning: true, Images: true, Json: true), model.Capabilities);
    }

    [Fact]
    public void Parse_KnownProviderWithoutNpm_GetsItsNativeFamily()
    {
        var model = Load().Find("anthropic", "claude-x")!;

        Assert.Equal(ProtocolFamily.AnthropicMessages, model.Family);
        Assert.True(model.Capabilities.Images);
        Assert.Null(model.Pricing);
    }

    [Fact]
    public void Parse_FiltersMediaToolLessAndInvalidEntries_PRV070()
    {
        var catalog = Load();

        Assert.Equal(["coder-1", "free", "claude-x"], catalog.Models.Select(m => m.Id));
        var reasons = catalog.Skipped.ToDictionary(s => s.Provider + "/" + s.Id, s => s.Reason);
        Assert.Equal("no_tool_calls", reasons["acme/chat-no-tools"]);
        Assert.Equal("media_model", reasons["acme/pixel-image-1"]);
        Assert.Equal("media_model", reasons["acme/voice-out"]);
        Assert.Equal("invalid_limit", reasons["acme/bad-limit"]);
        Assert.Equal("invalid_cost", reasons["acme/bad-cost"]);
        Assert.Equal("invalid_id", reasons["acme/url-id"]);
        Assert.Equal("entry_not_object", reasons["acme/not-object"]);
        Assert.Equal("provider_without_models", reasons["broken-provider/"]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public void Parse_MalformedDocument_IsAResultNotAnException(string json)
    {
        var result = ModelCatalog.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.True(result.Error.Code is "invalid_json" or "root_not_object");
    }

    [Fact]
    public void MaxOutputTokens_PerProvider_FeedsKnownLimits()
    {
        var limits = Load().MaxOutputTokens("acme");

        Assert.Equal(16000, limits["coder-1"]);
        Assert.False(limits.ContainsKey("free"));
    }

    [Fact]
    public void LoadSnapshot_CommittedSnapshot_CoversTheMainProvidersAndSkipsNothing()
    {
        var catalog = ModelCatalog.LoadSnapshot().Value;

        Assert.Empty(catalog.Skipped);
        foreach (var provider in new[] { "openai", "anthropic", "google", "deepseek", "alibaba", "openrouter", "ollama" })
        {
            Assert.Contains(catalog.Models, m => m.Provider == provider);
        }
        Assert.All(catalog.Models, m => Assert.True(m.MaxOutputTokens > 0 && m.ContextWindow > 0 && m.Pricing is not null));
        Assert.Equal(ProtocolFamily.Gemini, catalog.Find("google", "gemini-2.5-pro")!.Family);
        Assert.Equal(ProtocolFamily.OpenAIResponses, catalog.Find("openai", "gpt-5")!.Family);
    }

    [Fact]
    public void LoadSnapshot_CommittedSnapshot_ExposesItsUnverifiedSource()
    {
        var source = ModelCatalog.LoadSnapshot().Value.Source;

        Assert.NotNull(source);
        Assert.Contains("2026-12-09", source, StringComparison.Ordinal);
        Assert.Contains("unverified", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_UnderscoreKeys_AreMetadataNotProviders()
    {
        var catalog = ModelCatalog.Parse("""{"_source":"test data","_note":{"x":1}}""").Value;

        Assert.Equal("test data", catalog.Source);
        Assert.Empty(catalog.Models);
        Assert.Empty(catalog.Skipped);
    }

    [Fact]
    public void Parse_ModelLab_IsCanonicalAndUnknownIsNull()
    {
        var catalog = ModelCatalog.Parse("""
            {"r":{"models":{
              "q":{"tool_call":true,"lab":"qwen"},
              "x":{"tool_call":true,"lab":"somebody"},
              "n":{"tool_call":true}}}}
            """).Value;

        Assert.Equal("alibaba", catalog.Find("r", "q")!.Lab);
        Assert.Null(catalog.Find("r", "x")!.Lab);
        Assert.Null(catalog.Find("r", "n")!.Lab);
    }

    [Fact]
    public void LoadSnapshot_EveryModel_CarriesItsCanonicalLab()
    {
        var catalog = ModelCatalog.LoadSnapshot().Value;

        Assert.All(catalog.Models, m => Assert.NotNull(m.Lab));
        Assert.All(catalog.Models, m => Assert.Equal(m.Lab, ModelLabs.Normalize(m.Lab!)));
        Assert.Equal("alibaba", catalog.Find("openrouter", "qwen/qwen3-coder")!.Lab);
        Assert.Equal("alibaba", catalog.Find("ollama", "qwen2.5-coder:32b")!.Lab);
    }
}
