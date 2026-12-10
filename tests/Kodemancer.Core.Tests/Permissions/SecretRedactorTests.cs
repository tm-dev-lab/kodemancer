using System.Diagnostics;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Permissions;

/// <summary>M2-06 review F-03: the <c>key=value</c> pattern runs in linear time and still redacts what it did.</summary>
public sealed class SecretRedactorTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);

    public static TheoryData<string, string> Pathological => new()
    {
        { "dash run 8 KiB", string.Concat(Enumerable.Repeat("a-", 4000)) },
        { "base64url 64 KiB", Base64Url(64 * 1024) },
        { "keyword dense auth- 64 KiB", string.Concat(Enumerable.Repeat("auth-", 13_200)) },
        { "keyword dense token 64 KiB", string.Concat(Enumerable.Repeat("token", 13_200)) },
        { "keyword then long name no separator", "token" + string.Concat(Enumerable.Repeat("_x", 32_000)) },
    };

    [Theory]
    [MemberData(nameof(Pathological))]
    public void Redact_PathologicalLine_FinishesWithinBudget_LTP077(string name, string text)
    {
        SecretRedactor.Redact("warm up token=abc");
        var clock = Stopwatch.StartNew();

        var r = SecretRedactor.Redact(text);

        clock.Stop();
        Assert.True(clock.Elapsed < Budget, $"{name}: {clock.Elapsed.TotalMilliseconds} ms");
        Assert.NotEmpty(r);
    }

    [Theory]
    [InlineData("MY_API_TOKEN=abc123def", "MY_API_TOKEN=[REDACTED]")]
    [InlineData("client_secret: xyz789", "client_secret: [REDACTED]")]
    [InlineData("set Password = hunter22 now", "set Password = [REDACTED] now")]
    [InlineData("github_token_for_ci=abc", "github_token_for_ci=[REDACTED]")]
    [InlineData("x-auth-key:abc", "x-auth-key:[REDACTED]")]
    [InlineData("token=[REDACTED]", "token=[REDACTED]")]
    public void Redact_SecretAssignments_StillMasked_LTP077(string text, string expected) =>
        Assert.Equal(expected, SecretRedactor.Redact(text));

    [Fact]
    public void Redact_SecretAfterLongDashLine_StillMasked()
    {
        var text = string.Concat(Enumerable.Repeat("a-", 4000)) + " api_key=s3cr3tvalue";

        Assert.EndsWith("api_key=[REDACTED]", SecretRedactor.Redact(text), StringComparison.Ordinal);
    }

    private static string Base64Url(int length)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var random = new Random(42);
        return new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
    }
}
