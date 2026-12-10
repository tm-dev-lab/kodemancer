using System.Net;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Relax;
using Kodemancer.Core.Providers.Responses;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Agents;
using Kodemancer.Core.Tests.Providers.ChatCompletions;
using Kodemancer.Core.Tests.Providers.Transport;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Binding;

public sealed class TierResolverTests : IDisposable
{
    private readonly ScriptedServer _server = new();
    private readonly FakeTime _time = new();
    private readonly LoopHarness _loop = new(new ScriptedTool("run_command", a => ToolOutput.Ok("exit: 0"), readOnly: false));

    public void Dispose() => _loop.Dispose();

    private static ModelConfig Config(string json = ModelConfigLoaderTests.Sample) => ModelConfigLoader.Parse(json).Value;

    private TierResolver Resolver(ModelConfig? config = null, Func<string, SecretValue?>? keys = null, ModelCatalog? catalog = null) => new(
        config ?? Config(),
        catalog ?? ModelCatalog.LoadSnapshot().Value,
        keys ?? (_ => new SecretValue("sk-" + "test")),
        new BackendServices(new HttpClient(_server))
        {
            Transport = Harness.Transport,
            Time = _time,
            Pacers = new PacerRegistry(Harness.Transport, _time),
            Relax = new RelaxMemory(),
        });

    [Fact]
    public void Resolve_EachTier_BuildsTheBackendOfItsProtocolWithCatalogData()
    {
        var resolver = Resolver();

        var deep = resolver.Resolve(Tier.Deep).Value;
        var standard = resolver.Resolve(Tier.Standard).Value;
        var fast = resolver.Resolve(Tier.Fast).Value;

        Assert.IsType<AnthropicBackend>(deep.Backend);
        Assert.Equal(("claude", "claude-opus-4-5", Effort.High, "anthropic"), (deep.ConnectionId, deep.Model, deep.Effort, deep.Lab));
        Assert.Equal(64000, deep.MaxOutputTokens);
        Assert.Equal(200000, deep.ContextWindow);
        Assert.IsType<ResponsesBackend>(standard.Backend);
        Assert.Equal("openai", standard.Lab);
        Assert.Equal(1.25m, standard.Pricing!.InputPerMTok);
        Assert.IsType<ChatCompletionsBackend>(fast.Backend);
        Assert.Equal("alibaba", fast.Lab); // explicit "qwen", normalized
        Assert.Equal(8192, fast.MaxOutputTokens); // inferred catalog provider "ollama" from port 11434
    }

    [Fact]
    public async Task Resolve_Anthropic_FeedsCatalogMaxTokensIntoTheAdapter_PRV038()
    {
        _server.ThenJson(HttpStatusCode.OK, """{"type":"message","role":"assistant","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","usage":{"input_tokens":1,"output_tokens":1}}""");
        var deep = Resolver().Resolve(Tier.Deep).Value;

        var result = await Harness.Drive(_time, deep.Backend.CompleteAsync(new ModelRequest(deep.Model, [ChatMessage.User("hi")]), CancellationToken.None));

        Assert.True(result.IsSuccess);
        Assert.Contains("\"max_tokens\":64000", Assert.Single(_server.Requests).Body, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_UnboundTier_IsAnError()
    {
        var config = Config("""{"connections":[{"id":"a","protocol":"chat","baseUrl":"https://x.test/v1"}],"tiers":{"fast":{"connection":"a","model":"m"}}}""");

        Assert.Equal(new BindingError("tier_unbound", "Deep"), Resolver(config).Resolve(Tier.Deep).Error);
    }

    [Fact]
    public void Resolve_KeyNotAvailable_IsAnErrorNamingTheConnection()
    {
        var result = Resolver(keys: _ => null).Resolve(Tier.Deep);

        Assert.Equal(new BindingError("key_unavailable", "claude"), result.Error);
    }

    [Fact]
    public void Resolve_InvalidBaseUrl_IsAnInvalidConnection()
    {
        var config = Config("""{"connections":[{"id":"a","protocol":"chat","baseUrl":"ftp://x"}],"tiers":{"fast":{"connection":"a","model":"m"}}}""");

        var error = Resolver(config).Resolve(Tier.Fast).Error;

        Assert.StartsWith("invalid_connection:", error.Code, StringComparison.Ordinal);
        Assert.Equal("a", error.Subject);
    }

    [Fact]
    public void ResolveReviewer_SameLabAsExecutor_TakesTheFirstFallbackOfAnotherLab()
    {
        // Executor on Standard (openai); review prefers Standard (same lab), so it falls back to Deep (anthropic).
        var reviewer = Resolver().ResolveReviewer(Tier.Standard).Value;

        Assert.Equal(Tier.Deep, reviewer.Tier);
        Assert.Equal("anthropic", reviewer.Lab);
    }

    [Fact]
    public void ResolveReviewer_DifferentLabAlready_KeepsThePreferredTier()
    {
        Assert.Equal(Tier.Standard, Resolver().ResolveReviewer(Tier.Deep).Value.Tier);
    }

    [Fact]
    public void ResolveReviewer_NoOtherLab_IsReviewSameLab()
    {
        var config = Config("""
            {"connections":[{"id":"r","protocol":"chat","baseUrl":"https://openrouter.ai/api/v1"}],
             "tiers":{"standard":{"connection":"r","model":"openai/gpt-5"},"deep":{"connection":"r","model":"openai/gpt-5"}},
             "review":{"tier":"standard","requireDifferentLab":true,"fallbacks":["deep"]}}
            """);

        Assert.Equal(new BindingError("review_same_lab", "openai"), Resolver(config).ResolveReviewer(Tier.Standard).Error);
    }

    [Fact]
    public void ResolveReviewer_RouterModelsOfDifferentLabs_AreDifferent()
    {
        var config = Config("""
            {"connections":[{"id":"r","protocol":"chat","baseUrl":"https://openrouter.ai/api/v1"}],
             "tiers":{"standard":{"connection":"r","model":"openai/gpt-5"},"deep":{"connection":"r","model":"anthropic/claude-sonnet-4.5"}},
             "review":{"tier":"standard","requireDifferentLab":true,"fallbacks":["deep"]}}
            """);

        var reviewer = Resolver(config).ResolveReviewer(Tier.Standard).Value;

        Assert.Equal("anthropic", reviewer.Lab);
        Assert.Equal(64000, reviewer.MaxOutputTokens);
    }

    [Fact]
    public void Apply_CatalogLimitsAndPricing_FillLoopOptions()
    {
        var standard = Resolver().Resolve(Tier.Standard).Value;

        var options = standard.Apply(_loop.Options() with { MaxOutputTokens = 50_000 }).Value;

        Assert.Equal("gpt-5", options.Model);
        Assert.Equal(Effort.Medium, options.Effort);
        Assert.Equal(50_000, options.MaxOutputTokens); // a lower configured cap is kept
        Assert.Equal(400_000, options.ContextWindowTokens);
        Assert.Equal(new CachePrices(0.125m, 1.25m), options.CachePrices);
        Assert.NotNull(options.Pricer);
    }

    [Fact]
    public async Task Apply_Pricing_FeedsTheBudgetCap()
    {
        var entry = ModelCatalog.LoadSnapshot().Value.Find("anthropic", "claude-opus-4-5")!;
        var usage = new Usage(10_000, 2_000, 0, 0, null);
        var backend = new FakeModelBackend((_, i) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", $$"""{"command":"c{{i}}"}""")], usage));
        var resolved = new ResolvedModel(Tier.Deep, "claude", entry.Id, null, ProtocolFamily.AnthropicMessages, "anthropic", backend) { Entry = entry };
        var options = resolved.Apply(_loop.Options() with { Budget = new RunBudget(MaxUsd: 0.5m), MaxOutputTokens = 100 }).Value;

        var result = await _loop.Run(backend, options);

        // Each call: 10k input at $5/MTok + 2k output at $25/MTok = $0.10, priced from the catalog; the cap stops the run.
        Assert.Equal(new LoopOutcome.BudgetExceeded(BudgetLimitKind.Cost), result.Outcome);
        Assert.Equal(5, backend.TurnsPlayed);
        Assert.Equal(0.5m, result.Cost.Amount);
    }

    [Theory]
    [InlineData("claude-opus-5-5")]
    [InlineData("claude-sonnet-5-5")]
    [InlineData("claude-haiku-5-5")]
    public void Apply_CostCapOnClaude5Family_IsPriced(string id)
    {
        var entry = ModelCatalog.LoadSnapshot().Value.Find("anthropic", id)!;
        var resolved = new ResolvedModel(Tier.Deep, "claude", id, null, ProtocolFamily.AnthropicMessages, "anthropic", new FakeModelBackend((_, _) => ScriptedTurn.FromText("x"))) { Entry = entry };

        var result = resolved.Apply(_loop.Options() with { Budget = new RunBudget(MaxUsd: 1m), Pricer = null });

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Pricer);
    }

    [Fact]
    public void Apply_CostCapWithoutKnownPricing_IsPricingUnknown()
    {
        var resolved = new ResolvedModel(Tier.Fast, "local", "unlisted", null, ProtocolFamily.ChatCompletions, null, new FakeModelBackend((_, _) => ScriptedTurn.FromText("x")));

        var result = resolved.Apply(_loop.Options() with { Budget = new RunBudget(MaxUsd: 1m), Pricer = null });

        Assert.Equal(new BindingError("pricing_unknown", "unlisted"), result.Error);
    }

    [Fact]
    public void Apply_NoCostCapWithoutKnownPricing_Succeeds()
    {
        var resolved = new ResolvedModel(Tier.Fast, "local", "unlisted", null, ProtocolFamily.ChatCompletions, null, new FakeModelBackend((_, _) => ScriptedTurn.FromText("x")));

        Assert.True(resolved.Apply(_loop.Options() with { Budget = null, Pricer = null }).IsSuccess);
    }

    [Fact]
    public void ResolveReviewer_TwoConnectionsWithoutLab_FailsClosedAsLabUnknown()
    {
        var config = Config("""
            {"connections":[{"id":"a","protocol":"chat","baseUrl":"https://a.example.test/v1"},
                            {"id":"b","protocol":"chat","baseUrl":"https://b.example.test/v1"}],
             "tiers":{"standard":{"connection":"a","model":"m1"},"deep":{"connection":"b","model":"m2"}},
             "review":{"tier":"deep","requireDifferentLab":true,"fallbacks":[]}}
            """);

        Assert.Equal(new BindingError("lab_unknown", "a"), Resolver(config).ResolveReviewer(Tier.Standard).Error);
    }

    [Fact]
    public void ResolveReviewer_AlibabaQwenAgainstOpenRouterQwen_IsReviewSameLab()
    {
        // The catalog lists both as lab alibaba; the router prefix "qwen/" is never read as a lab.
        var config = Config("""
            {"connections":[{"id":"dashscope","protocol":"chat","baseUrl":"https://dashscope-intl.aliyuncs.com/compatible-mode/v1","keyRef":"credman:X"},
                            {"id":"router","protocol":"chat","baseUrl":"https://openrouter.ai/api/v1","keyRef":"credman:X"}],
             "tiers":{"standard":{"connection":"dashscope","model":"qwen3-coder-plus"},"deep":{"connection":"router","model":"qwen/qwen3-coder"}},
             "review":{"tier":"deep","requireDifferentLab":true,"fallbacks":[]}}
            """);
        var resolver = Resolver(config);

        Assert.Equal("alibaba", resolver.Resolve(Tier.Deep).Value.Lab);
        Assert.Equal(new BindingError("review_same_lab", "alibaba"), resolver.ResolveReviewer(Tier.Standard).Error);
    }

    [Fact]
    public void ResolveReviewer_OllamaQwenAgainstAlibabaQwen_IsReviewSameLab()
    {
        var config = Config("""
            {"connections":[{"id":"local","protocol":"chat","baseUrl":"http://localhost:11434/v1"},
                            {"id":"qwen","protocol":"chat","baseUrl":"https://dashscope-intl.aliyuncs.com/compatible-mode/v1","keyRef":"credman:X"}],
             "tiers":{"standard":{"connection":"qwen","model":"qwen3-coder-plus"},"fast":{"connection":"local","model":"qwen2.5-coder:32b"}},
             "review":{"tier":"fast","requireDifferentLab":true,"fallbacks":[]}}
            """);

        Assert.Equal(new BindingError("review_same_lab", "alibaba"), Resolver(config).ResolveReviewer(Tier.Standard).Error);
    }

    [Fact]
    public void ResolveReviewer_OllamaModelOutsideTheCatalogWithoutLab_IsLabUnknown()
    {
        var config = Config("""
            {"connections":[{"id":"local","protocol":"chat","baseUrl":"http://localhost:11434/v1"},
                            {"id":"claude","protocol":"anthropic","keyRef":"credman:X"}],
             "tiers":{"standard":{"connection":"claude","model":"claude-opus-4-5"},"fast":{"connection":"local","model":"my-finetune:7b"}},
             "review":{"tier":"fast","requireDifferentLab":true,"fallbacks":[]}}
            """);
        var resolver = Resolver(config);

        Assert.Null(resolver.Resolve(Tier.Fast).Value.Lab);
        Assert.Equal(new BindingError("lab_unknown", "local"), resolver.ResolveReviewer(Tier.Standard).Error);
        Assert.Equal(new BindingError("lab_unknown", "local"), resolver.ResolveReviewer(Tier.Fast).Error);
    }

    [Fact]
    public void ResolveReviewer_OllamaWithExplicitQwenLab_IsAlibabaAndDiffersFromAnthropic()
    {
        var config = Config("""
            {"connections":[{"id":"local","protocol":"chat","baseUrl":"http://localhost:11434/v1","lab":"qwen"},
                            {"id":"claude","protocol":"anthropic","keyRef":"credman:X"}],
             "tiers":{"standard":{"connection":"claude","model":"claude-opus-4-5"},"fast":{"connection":"local","model":"my-finetune:7b"}},
             "review":{"tier":"fast","requireDifferentLab":true,"fallbacks":[]}}
            """);

        var reviewer = Resolver(config).ResolveReviewer(Tier.Standard).Value;

        Assert.Equal(Tier.Fast, reviewer.Tier);
        Assert.Equal("alibaba", reviewer.Lab);
    }

    [Fact]
    public void Resolve_CatalogEntryWithoutLab_HasUnknownLab()
    {
        var catalog = ModelCatalog.Parse("""{"acme":{"models":{"coder-1":{"tool_call":true,"limit":{"context":1000,"output":100}}}}}""").Value;
        var config = Config("""
            {"connections":[{"id":"a","protocol":"chat","baseUrl":"https://a.example.test/v1","catalogProvider":"acme"}],
             "tiers":{"fast":{"connection":"a","model":"coder-1"}}}
            """);

        var resolved = Resolver(config, catalog: catalog).Resolve(Tier.Fast).Value;

        Assert.NotNull(resolved.Entry);
        Assert.Null(resolved.Lab);
    }

    [Fact]
    public void ResolveReviewer_UnknownCandidateThenKnownFallback_TakesTheFallback()
    {
        var config = Config("""
            {"connections":[{"id":"x","protocol":"chat","baseUrl":"https://x.example.test/v1"},
                            {"id":"oai","protocol":"responses","baseUrl":"https://api.openai.com/v1","keyRef":"credman:X"},
                            {"id":"claude","protocol":"anthropic","keyRef":"credman:X"}],
             "tiers":{"standard":{"connection":"oai","model":"gpt-5"},"fast":{"connection":"x","model":"m"},"deep":{"connection":"claude","model":"claude-opus-4-5"}},
             "review":{"tier":"fast","requireDifferentLab":true,"fallbacks":["deep"]}}
            """);

        Assert.Equal(Tier.Deep, Resolver(config).ResolveReviewer(Tier.Standard).Value.Tier);
    }

    [Fact]
    public void ResolveReviewer_ExplicitLabs_StillDecide()
    {
        var config = Config("""
            {"connections":[{"id":"a","protocol":"chat","baseUrl":"https://a.example.test/v1","lab":"Qwen"},
                            {"id":"b","protocol":"chat","baseUrl":"https://b.example.test/v1","lab":"qwen"},
                            {"id":"c","protocol":"chat","baseUrl":"https://c.example.test/v1","lab":"mistral"}],
             "tiers":{"standard":{"connection":"a","model":"m1"},"fast":{"connection":"b","model":"m2"},"deep":{"connection":"c","model":"m3"}},
             "review":{"tier":"fast","requireDifferentLab":true,"fallbacks":["deep"]}}
            """);

        var reviewer = Resolver(config).ResolveReviewer(Tier.Standard).Value;

        Assert.Equal(Tier.Deep, reviewer.Tier);
        Assert.Equal("mistral", reviewer.Lab);
    }

    [Fact]
    public void Lab_ExplicitConnectionLab_WinsOverTheCatalog()
    {
        var entry = ModelCatalog.LoadSnapshot().Value.Find("openrouter", "qwen/qwen3-coder");
        var plain = new ConnectionConfig("r", ProtocolFamily.ChatCompletions, "https://openrouter.ai/api/v1", null);

        Assert.Equal("alibaba", TierResolver.Lab(plain, entry));
        Assert.Equal("meta", TierResolver.Lab(plain with { Lab = "meta" }, entry));
        Assert.Null(TierResolver.Lab(plain, null));
    }
}
