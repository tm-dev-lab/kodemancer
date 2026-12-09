using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Models;

public class ProviderErrorTests
{
    [Fact]
    public void BadResponseKind_Values_MatchClosedVocabulary()
    {
        // PRV-011: exactly these nine kinds.
        string[] expected = ["invalid_json", "provider_error", "incomplete", "unsupported_status", "empty", "no_final", "too_large", "throttled", "transport"];
        Assert.Equal(expected, Enum.GetValues<BadResponseKind>().Select(k => k.ToCode()).ToArray());
    }

    [Fact]
    public void ProviderError_Variants_AreClosedSet()
    {
        // PRV-007: user-facing failures use a closed vocabulary.
        var variants = typeof(ProviderError).GetNestedTypes()
            .Where(t => t.IsSubclassOf(typeof(ProviderError))).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["BadResponse", "ConnectFailed", "HttpStatus", "InvalidConfig", "Limit", "Timeout"], variants);
    }

    [Fact]
    public void LimitKind_Values_AreBillingSpendAndDailyQuota() =>
        Assert.Equal([LimitKind.Billing, LimitKind.SpendLimit, LimitKind.DailyQuota], Enum.GetValues<LimitKind>()); // PRV-023

    [Theory]
    [InlineData("Server_Error", "server_error")]
    [InlineData("429", "429")]
    public void ProviderCode_TryCreate_ValidCode_Lowercased(string raw, string expected)
    {
        // PRV-008
        Assert.Equal(expected, ProviderCode.TryCreate(raw)?.Value);
    }

    [Theory]
    [InlineData("sk-x/y")]
    [InlineData("sk_abc")]
    [InlineData("ghp_abc")]
    [InlineData("xai-abc")]
    [InlineData("err_abc123def456ghi789jkl")]
    [InlineData("has space")]
    [InlineData("")]
    [InlineData(null)]
    public void ProviderCode_TryCreate_UnsafeCode_ReturnsNull(string? raw) => Assert.Null(ProviderCode.TryCreate(raw)); // PRV-008

    [Fact]
    public void ProviderCode_TryCreate_LongLettersOnlyRun_IsAccepted()
    {
        // PRV-008: only runs that mix letters and digits look like secrets.
        Assert.NotNull(ProviderCode.TryCreate("context_length_exceeded"));
    }

    [Fact]
    public void BadResponse_WithCode_EqualsStructurally()
    {
        var a = new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("x"));
        var b = new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("X"));
        Assert.Equal(a, b);
    }
}
