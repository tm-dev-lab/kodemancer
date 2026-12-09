using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class WaitParsingTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("5", 5)]
    [InlineData(" 0 ", 0)]
    [InlineData("Thu, 01 Jan 2026 12:00:30 GMT", 30)]
    public void ParseRetryAfter_SecondsAndHttpDates_AreParsed_PRV014(string value, double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), WaitParsing.ParseRetryAfter(value, Now));

    [Theory]
    [InlineData("Thu, 01 Jan 2026 11:00:00 GMT")] // past
    [InlineData("tomorrow")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Fri, 31 Dec 9999 23:59:59 GMT")] // far future clamps, never overflows
    public void ParseRetryAfter_PastInvalidOrHostile_FallsBackOrClampsWithoutThrowing_PRV014(string? value)
    {
        var wait = WaitParsing.ParseRetryAfter(value, Now);
        Assert.True(wait is null || wait <= TimeSpan.FromDays(1));
    }

    [Fact]
    public void ParseRetryAfter_HugeInteger_ClampsSoTheCapApplies_PRV014() =>
        Assert.Equal(TimeSpan.FromDays(1), WaitParsing.ParseRetryAfter("999999999999999999999999999999", Now));

    [Theory]
    [InlineData("6m0s", 360)]
    [InlineData("1s", 1)]
    [InlineData("20ms", 0.02)]
    [InlineData("1.5s", 1.5)]
    [InlineData("1h2m", 3720)]
    [InlineData("30", 30)]
    public void ParseDuration_UnitComponents_AreParsed_PRV021_PRV024(string value, double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), WaitParsing.ParseDuration(value));

    [Theory]
    [InlineData("soon")]
    [InlineData("5x")]
    [InlineData("s")]
    [InlineData("1.s")]
    [InlineData("")]
    public void ParseDuration_Invalid_IsIgnored_PRV021(string value) =>
        Assert.Null(WaitParsing.ParseDuration(value));
}
