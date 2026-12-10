using Kodemancer.Core.Agents;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Catalog;

public class ModelPricingTests
{
    [Fact]
    public void Price_SplitsPromptIntoFreshCachedAndWritten_PRV066()
    {
        var pricing = new ModelPricing(InputPerMTok: 3, OutputPerMTok: 15, CacheReadPerMTok: 0.3m, CacheWritePerMTok: 3.75m);

        // prompt 1M = 600k fresh + 300k cache read + 100k cache write; completion 200k.
        var cost = pricing.Price(new Usage(1_000_000, 200_000, 300_000, 0, 100_000));

        Assert.Equal((0.6m * 3) + (0.3m * 0.3m) + (0.1m * 3.75m) + (0.2m * 15), cost.Amount);
    }

    [Fact]
    public void Price_ReasoningPriceAppliesToReasoningShareOfCompletion()
    {
        var pricing = new ModelPricing(1, 2, ReasoningPerMTok: 4);

        var cost = pricing.Price(new Usage(0, 1_000_000, 0, 250_000, null));

        Assert.Equal((0.75m * 2) + (0.25m * 4), cost.Amount);
    }

    [Fact]
    public void Price_UnlistedCachePrices_FallBackToInput()
    {
        var pricing = new ModelPricing(2, 8);

        Assert.Equal(2m, pricing.Price(new Usage(1_000_000, 0, 500_000, 0, null)).Amount);
        Assert.Null(pricing.CachePrices);
    }

    [Fact]
    public void CachePrices_ListedRead_FeedsCompactionEconomics_LTP026()
    {
        Assert.Equal(new CachePrices(0.3m, 3.75m), new ModelPricing(3, 15, 0.3m, 3.75m).CachePrices);
        Assert.Equal(new CachePrices(0.1m, 1m), new ModelPricing(1, 5, 0.1m).CachePrices);
    }

    [Theory]
    [InlineData("claude-opus-5-5", 4, 20, 0.2, 5)]
    [InlineData("claude-sonnet-5-5", 2, 10, 0.1, 2.5)]
    [InlineData("claude-haiku-5-5", 0.1, 0.5, 0.01, 0.125)]
    [InlineData("claude-opus-5", 5, 25, 0.5, 6.25)]
    [InlineData("claude-sonnet-5", 2, 10, 0.2, 2.5)]
    public void Snapshot_Claude5Family_HasModelsDevPricesAndLimits(string id, double input, double output, double read, double write)
    {
        var entry = ModelCatalog.LoadSnapshot().Value.Find("anthropic", id)!;

        Assert.NotNull(entry);
        Assert.Equal(1_000_000, entry.ContextWindow);
        Assert.Equal(128_000, entry.MaxOutputTokens);
        var p = entry.Pricing!;
        Assert.Equal((decimal)input, p.InputPerMTok);
        Assert.Equal((decimal)output, p.OutputPerMTok);
        Assert.Equal((decimal)read, p.CacheReadPerMTok);
        Assert.Equal((decimal)write, p.CacheWritePerMTok);
    }

    [Fact]
    public void Snapshot_ClaudeOpus55_SpendForKnownUsage()
    {
        var p = ModelCatalog.LoadSnapshot().Value.Find("anthropic", "claude-opus-5-5")!.Pricing!;

        // 50k prompt = 30k fresh + 15k cache read + 5k cache write; 10k completion.
        var cost = p.Price(new Usage(50_000, 10_000, 15_000, 0, 5_000));

        Assert.Equal((0.03m * 4) + (0.015m * 0.2m) + (0.005m * 5) + (0.01m * 20), cost.Amount);
    }

    [Fact]
    public void Snapshot_ClaudeHaiku55_AboveContextTier_PricesWholeCallAtTierRates()
    {
        var p = ModelCatalog.LoadSnapshot().Value.Find("anthropic", "claude-haiku-5-5")!.Pricing!;

        Assert.Equal(100_000, p.AboveContext!.ContextTokens);
        // At the threshold: base rates. 100k prompt (80k fresh + 20k read) + 10k output.
        Assert.Equal((0.08m * 0.1m) + (0.02m * 0.01m) + (0.01m * 0.5m), p.Price(new Usage(100_000, 10_000, 20_000, 0, null)).Amount);
        // Above it: every token at the tier rates. 200k prompt (150k fresh + 40k read + 10k write) + 10k output.
        Assert.Equal((0.15m * 0.5m) + (0.04m * 0.05m) + (0.01m * 0.625m) + (0.01m * 2.5m), p.Price(new Usage(200_000, 10_000, 40_000, 0, 10_000)).Amount);
    }

    [Fact]
    public void Parse_MalformedContextTier_IsBad_OtherTierTypesIgnored()
    {
        const string Bad = """{"p":{"models":{"m":{"id":"m","tool_call":true,"cost":{"input":1,"output":2,"tiers":[{"input":"x","output":2,"tier":{"type":"context","size":10}}]},"limit":{"context":100,"output":10}}}}}""";
        const string Other = """{"p":{"models":{"m":{"id":"m","tool_call":true,"cost":{"input":1,"output":2,"tiers":[{"input":9,"output":9,"tier":{"type":"batch"}}]},"limit":{"context":100,"output":10}}}}}""";

        Assert.Contains(new SkippedEntry("p", "m", "invalid_cost"), ModelCatalog.Parse(Bad).Value.Skipped);
        var other = ModelCatalog.Parse(Other).Value.Find("p", "m")!.Pricing!;
        Assert.Null(other.AboveContext);
        Assert.Equal(1m, other.InputPerMTok);
    }
}
