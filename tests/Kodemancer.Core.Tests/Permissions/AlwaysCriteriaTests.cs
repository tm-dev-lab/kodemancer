using System.Text;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class AlwaysCriteriaTests
{
    [Theory]
    [InlineData("dotnet test")]
    [InlineData("npm   run lint")]
    [InlineData("git log --oneline -n 5")]
    public void Check_PlainLiteral_IsAllowable_LTP072(string command) =>
        Assert.Equal(AlwaysDeniedReason.None, AlwaysCriteria.Check(command, AgentRole.Developer, windows: false));

    [Theory]
    [InlineData("python x.py", AlwaysDeniedReason.Arbitrary)]
    [InlineData("sh -c ls", AlwaysDeniedReason.Arbitrary)]
    [InlineData("FOO=1 ls", AlwaysDeniedReason.Arbitrary)]
    [InlineData("dotnet run", AlwaysDeniedReason.Arbitrary)]
    [InlineData("grep \"a b\" x", AlwaysDeniedReason.Operators)]
    [InlineData("ls *", AlwaysDeniedReason.Operators)]
    [InlineData("ls a;b", AlwaysDeniedReason.Operators)]
    [InlineData("", AlwaysDeniedReason.Generic)]
    [InlineData("git push", AlwaysDeniedReason.Generic)] // not Allow against itself (denied by LTP-056).
    [InlineData("rm -rf /", AlwaysDeniedReason.Generic)]
    [InlineData("/ws/x/git status", AlwaysDeniedReason.Generic)] // LTP-054: an untrusted program path is never Allow against itself.
    public void Check_Refusals_ReportStableReason_LTP072(string command, AlwaysDeniedReason expected) =>
        Assert.Equal(expected, AlwaysCriteria.Check(command, AgentRole.Developer, windows: false));

    [Fact]
    public void Check_Secret_IsRefused_LTP072()
    {
        var key = "sk-" + "test0123456789abcdef";
        Assert.Equal(AlwaysDeniedReason.Secret, AlwaysCriteria.Check("deploy --key " + key, AgentRole.Developer, windows: false));
        Assert.Equal("secret", AlwaysCriteria.Code(AlwaysDeniedReason.Secret));
    }

    [Fact]
    public void Check_TooLong_IsGeneric_LTP072() =>
        Assert.Equal(AlwaysDeniedReason.Generic, AlwaysCriteria.Check("ls " + new string('a', 5000), AgentRole.Developer, windows: false));

    [Theory]
    [InlineData("  echo   a  ", "echo a")]
    [InlineData("echo \"a  b\"", "echo \"a  b\"")]
    [InlineData("echo\t\"a\tb\"  x", "echo \"a\tb\" x")]
    [InlineData("echo \"a  b", "echo \"a  b")] // unclosed quote kept byte for byte.
    [InlineData("echo a\\  b", "echo a\\  b")] // `\` keeps the next character.
    public void GrantKey_CollapsesOnlyOutsideQuotes_LTP073(string input, string expected) =>
        Assert.Equal(expected, AlwaysCriteria.GrantKey(input));

    [Fact]
    public void GrantKey_DifferentSpacingInsideQuotes_DiffersLTP073() =>
        Assert.NotEqual(AlwaysCriteria.GrantKey("echo \"a  b\""), AlwaysCriteria.GrantKey("echo \"a b\""));

    [Fact]
    public void Redact_KnownShapes_AreMasked_LTP077()
    {
        var openAi = "sk-" + "abcdefghijklmnop1234";
        var gh = "ghp_" + new string('a', 36);
        var text = $"curl -H \"Authorization: Bearer abcdefghijk123\" https://user:pa55word@host/x --api-key={openAi} {gh} PASSWORD=hunter22";
        var r = SecretRedactor.Redact(text);
        Assert.DoesNotContain(openAi, r, StringComparison.Ordinal);
        Assert.DoesNotContain(gh, r, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijk123", r, StringComparison.Ordinal);
        Assert.DoesNotContain("pa55word", r, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter22", r, StringComparison.Ordinal);
        Assert.False(SecretRedactor.ContainsSecret("dotnet test --filter Foo"));
    }

    [Fact]
    public void ForEvent_LongText_TruncatesOnCharBoundary_LTP077()
    {
        var text = new string('é', 3000);
        var r = SecretRedactor.ForEvent(text);
        Assert.EndsWith(SecretRedactor.TruncationMarker, r, StringComparison.Ordinal);
        var body = r[..^SecretRedactor.TruncationMarker.Length];
        Assert.True(Encoding.UTF8.GetByteCount(body) <= SecretRedactor.MaxEventBytes);
        Assert.All(body, c => Assert.Equal('é', c));
    }
}
