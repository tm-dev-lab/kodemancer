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
}
