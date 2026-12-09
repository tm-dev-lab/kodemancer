using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class QuotaAndOutputCeilingTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static QuotaSnapshot Parse(params (string Name, string Value)[] headers)
    {
        using var response = new HttpResponseMessage();
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }
        return QuotaHeaders.Parse(response.Headers, Now);
    }

    [Fact]
    public void Parse_OpenAiHeaders_AreRead_PRV021()
    {
        var quota = Parse(
            ("x-ratelimit-remaining-requests", "59"), ("x-ratelimit-remaining-tokens", "149000"),
            ("x-ratelimit-reset-requests", "1s"), ("x-ratelimit-reset-tokens", "6m0s"),
            ("x-ratelimit-limit-requests", "60"), ("x-ratelimit-limit-tokens", "150000"));
        Assert.Equal(new QuotaSnapshot(59, 149000, Now.AddSeconds(1), Now.AddMinutes(6), 60, 150000, null), quota);
    }

    [Fact]
    public void Parse_InvalidValuesAndZeroLimits_AreIgnored_PRV021()
    {
        var quota = Parse(
            ("x-ratelimit-remaining-requests", "lots"), ("x-ratelimit-reset-requests", "soon"),
            ("x-ratelimit-limit-requests", "0"), ("x-ratelimit-limit-tokens", "-5"), ("x-ratelimit-remaining-tokens", "0"));
        Assert.Equal(QuotaSnapshot.Empty with { RemainingTokens = 0 }, quota);
    }

    [Fact]
    public void Parse_AnthropicHeaders_AreReadWithTheRfc3339Reset_PRV021()
    {
        var quota = Parse(
            ("anthropic-ratelimit-requests-remaining", "3"), ("anthropic-ratelimit-requests-reset", "2026-01-01T12:00:30Z"),
            ("anthropic-ratelimit-requests-limit", "50"),
            ("anthropic-ratelimit-input-tokens-remaining", "9000"), ("anthropic-ratelimit-input-tokens-reset", "2026-01-01T11:00:00Z"),
            ("anthropic-ratelimit-input-tokens-limit", "40000"), ("anthropic-ratelimit-output-tokens-limit", "8000"));
        // The past token reset is ignored.
        Assert.Equal(new QuotaSnapshot(3, 9000, Now.AddSeconds(30), null, 50, 40000, 8000), quota);
    }

    [Fact]
    public void Parse_XHeadersPresent_WinOverAnthropicOnes_PRV021()
    {
        var quota = Parse(("x-ratelimit-limit-requests", "10"), ("anthropic-ratelimit-requests-limit", "50"));
        Assert.Equal(10, quota.LimitRequests);
    }

    [Fact]
    public void Observe_OutputHeader_NeverRaisesTheModelLimit_PRV022()
    {
        var pacer = new RateLimitPacer(TransportOptions.Default, new FakeTime());
        pacer.Observe(QuotaSnapshot.Empty with { OutputTokensLimit = 64_000 });
        Assert.Equal(32_000, pacer.OutputCeiling.Resolve(32_000));
        pacer.Observe(QuotaSnapshot.Empty with { OutputTokensLimit = 8_000 });
        Assert.Equal(8_000, pacer.OutputCeiling.Resolve(32_000));
    }

    [Fact]
    public void TryReduceFrom429_CitedNumber_ReducesOncePerPair_PRV022()
    {
        var ceiling = new OutputTokenCeiling(TransportOptions.Default);
        Assert.True(ceiling.TryReduceFrom429("rate limit of 16,000 output tokens per minute", 32_000));
        Assert.Equal(16_000, ceiling.Resolve(32_000));
        Assert.False(ceiling.TryReduceFrom429("rate limit of 4,000 output tokens per minute", 16_000));
        Assert.Equal(16_000, ceiling.Resolve(32_000));
    }

    [Fact]
    public void TryReduceFrom429_CitedNumberAtLeastCurrent_KeepsTheSingleReduction_PRV022()
    {
        var ceiling = new OutputTokenCeiling(TransportOptions.Default);
        Assert.False(ceiling.TryReduceFrom429("limit 64000 output tokens", 32_000));
        Assert.Equal(32_000, ceiling.Resolve(32_000));
        Assert.True(ceiling.TryReduceFrom429("too many output_tokens", 32_000));
        Assert.Equal(16_000, ceiling.Resolve(32_000));
    }

    [Theory]
    [InlineData("too many output tokens", 3000, 1500)]
    [InlineData("too many output tokens", 1500, 1024)]
    [InlineData("limit 100 output tokens", 8000, 4000)]
    public void TryReduceFrom429_NoUsableNumber_HalvesWithA1024Floor_PRV022(string message, long current, long expected)
    {
        var ceiling = new OutputTokenCeiling(TransportOptions.Default);
        Assert.True(ceiling.TryReduceFrom429(message, current));
        Assert.Equal(expected, ceiling.Resolve(current));
    }

    [Fact]
    public void TryReduceFrom429_MessageWithoutOutputTokens_DoesNothing_PRV022()
    {
        var ceiling = new OutputTokenCeiling(TransportOptions.Default);
        Assert.False(ceiling.TryReduceFrom429("rate limit of 10 requests per minute", 8000));
        Assert.Equal(8000, ceiling.Resolve(8000));
    }
}
