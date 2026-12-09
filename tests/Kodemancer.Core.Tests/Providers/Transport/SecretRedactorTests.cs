using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class SecretRedactorTests
{
    private static readonly string Key = "my-" + "connection-secret-42";

    [Fact]
    public void Redact_ConnectionSecret_IsReplacedEverywhere_PRV007()
    {
        var redactor = new SecretRedactor([Key]);
        var text = redactor.Redact($"bad key {Key}; again {Key}");
        Assert.Equal("bad key ***; again ***", text);
    }

    [Fact]
    public void Redact_WellKnownKeyShapes_AreMaskedEvenIfUnknown_PRV007()
    {
        var other = "sk-" + "ant-api03-abcdefghijklmnop";
        var google = "AIza" + "SyAbcdefghijklmnop";
        var text = SecretRedactor.None.Redact($"echo {other} and {google}");
        Assert.DoesNotContain(other, text, StringComparison.Ordinal);
        Assert.DoesNotContain(google, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Snippet_LongBody_IsRedactedThenFlattenedThenCappedAt300_PRV007()
    {
        var redactor = new SecretRedactor([Key]);
        // The key straddles the cap: redaction must run before trimming so no fragment survives.
        var body = new string('x', 290) + "\n" + Key + new string('y', 500);
        var snippet = redactor.Snippet(body, TransportOptions.Default.ErrorSnippetChars);
        Assert.Equal(300, snippet.Length);
        Assert.DoesNotContain("\n", snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("connection-secret", snippet, StringComparison.Ordinal);
        Assert.Contains("***", snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactAndTrim_MultiByteText_CutsOnCharacterBoundary_PRV056()
    {
        var text = "ação" + new string('é', 10);
        var head = SecretRedactor.None.RedactAndTrim(text, 7, keepEnd: false);
        var tail = SecretRedactor.None.RedactAndTrim(text, 7, keepEnd: true);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(head) <= 7);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(tail) <= 7);
        Assert.StartsWith("aç", head, StringComparison.Ordinal);
        Assert.Equal("ééé", tail);
    }
}
