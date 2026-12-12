using System.Text;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>M3-22b: the bounded texts of a session log are redacted before they are cut (LTP-077, DLV-048).</summary>
public class LogTailTests
{
    private static readonly string Key = "sk-" + "test" + Guid.NewGuid().ToString("N")[..16];

    [Fact]
    public void Of_LongOutput_KeepsTheLastLinesWithAMarker()
    {
        var text = string.Join('\n', Enumerable.Range(1, 100).Select(i => "line " + i));

        var tail = LogTail.Of(text);

        var lines = tail.Split('\n');
        Assert.Equal("[... 60 earlier lines not kept in the log]", lines[0]);
        Assert.Equal(LogTail.MaxLines + 1, lines.Length);
        Assert.Equal("line 100", lines[^1]);
    }

    [Fact]
    public void Of_KeyAcrossTheByteCut_NoFragmentLeaks_LTP077()
    {
        // One long line, the key placed so a cut made before redaction would keep its second half.
        var text = new string('a', 100) + " " + Key + " " + new string('b', LogTail.MaxBytes - 10);

        var tail = LogTail.Of(text);

        Assert.DoesNotContain(Key[^8..], tail, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(tail), 1, LogTail.MaxBytes + 64);
        Assert.StartsWith("[... ", tail, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_KeyInArguments_RedactedThenCutToOneLine()
    {
        var args = "{\"command\":\"npm whoami --token=" + Key + "\",\n\"cwd\":\".\"}" + new string('z', 1000);

        var summary = LogTail.Summary(args);

        Assert.DoesNotContain(Key, summary, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, summary, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', summary);
        Assert.EndsWith(SecretRedactor.TruncationMarker, summary, StringComparison.Ordinal);
        Assert.Equal(LogTail.SummaryChars + SecretRedactor.TruncationMarker.Length, summary.Length);
    }

    [Fact]
    public void Of_NullOrEmpty_IsEmpty()
    {
        Assert.Equal(string.Empty, LogTail.Of(null));
        Assert.Equal(string.Empty, LogTail.Of("\n\n"));
    }
}
