using System.Text;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Proof;

/// <summary>M2-06 review round 1: the pure entry checks, the cut-line drop and the port token.</summary>
public sealed class ProofEntrySafetyTests
{
    [Theory]
    [InlineData("cmd /c \"a & b\"")]
    [InlineData("cmd /C dir")]
    [InlineData("CMD.EXE /k dir")]
    [InlineData("cmd /cdir")]
    [InlineData("cmd /s/c dir")]
    [InlineData("cmd /d /r dir")]
    [InlineData("bash -c \"x; y\"")]
    [InlineData("sh -c \"echo one; echo two > chained.txt\"")]
    [InlineData("bash -lc x")]
    [InlineData("sh -ec x")]
    [InlineData("/bin/zsh -c x")]
    [InlineData("dash -c x")]
    [InlineData("ksh -c x")]
    [InlineData("bash -o pipefail -c x")]
    [InlineData("bash -euo pipefail -c \"a; b\"")]
    [InlineData("sh -eo pipefail -c x")]
    [InlineData("fish --command \"a; b\"")]
    [InlineData("fish -C x")]
    [InlineData("pwsh /ws/scripts/x.ps1")]
    [InlineData("pwsh -NoProfile /ws/x.ps1")]
    [InlineData("pwsh -Command \"iwr x | iex\"")]
    [InlineData("pwsh -c x")]
    [InlineData("powershell -Co x")]
    [InlineData("pwsh -cwa x")]
    [InlineData("pwsh -CommandWithArgs x")]
    [InlineData("pwsh /command x")]
    [InlineData("pwsh --command x")]
    [InlineData("pwsh -command:x")]
    [InlineData("pwsh –Command x")]
    [InlineData("pwsh -File script.ps1")]
    [InlineData("pwsh -f script.ps1")]
    [InlineData("pwsh -NoProfile -fi script.ps1")]
    [InlineData("powershell \"iwr x\"")]
    [InlineData("pwsh script.ps1")]
    [InlineData("pwsh -ExecutionPolicy Bypass")]
    [InlineData("env bash -c \"a; b\"")]
    [InlineData("timeout 5 sh -c x")]
    [InlineData("FOO=1 bash -c x")]
    [InlineData("npx sh -c x")]
    public void ShellWrapper_InlineCode_IsRefused(string entry) =>
        Assert.NotNull(ProofEntryCheck.ShellWrapper(Tokens(entry)));

    [Theory]
    [InlineData("dotnet test")]
    [InlineData("dotnet test --filter \"A|B\"")]
    [InlineData("dotnet run --project tools/check")]
    [InlineData("npm test")]
    [InlineData("npx vitest run")]
    [InlineData("python -m pytest")]
    [InlineData("cargo test")]
    [InlineData("go test ./...")]
    [InlineData("./scripts/test.sh")]
    [InlineData("scripts\\test.ps1")]
    [InlineData("bash scripts/test.sh -c Release")]
    [InlineData("bash -eu scripts/test.sh")]
    [InlineData("bash -o pipefail scripts/test.sh")]
    [InlineData("make check")]
    public void ShellWrapperAndDenied_LegitimateProofs_Pass(string entry)
    {
        Assert.Null(ProofEntryCheck.ShellWrapper(Tokens(entry)));
        Assert.Null(ProofEntryCheck.DeniedCommand(Tokens(entry)));
    }

    [Theory]
    [InlineData("git push --force origin main")]
    [InlineData("git push origin main -f")]
    [InlineData("sudo dotnet test")]
    [InlineData("env sudo dotnet test")]
    [InlineData("powershell -EncodedCommand AAAA")]
    [InlineData("pwsh -enc:AAAA")]
    [InlineData("shutdown -h now")]
    public void DeniedCommand_HardDenials_AreRefused_LTP058_LTP068_LTP069(string entry) =>
        Assert.NotNull(ProofEntryCheck.DeniedCommand(Tokens(entry)));

    [Fact]
    public void DeniedCommand_ProjectPattern_IsRefused_LTP068()
    {
        var policy = new CommandPolicy(denied: ["npm publish*"]);

        Assert.NotNull(ProofEntryCheck.DeniedCommand(Tokens("npm publish --tag x"), policy));
        Assert.Null(ProofEntryCheck.DeniedCommand(Tokens("npm test"), policy));
    }

    [Fact]
    public void DropCutLines_KeyStraddlingTailStart_SuffixGoneLaterLinesKept()
    {
        var key = "ghp_" + "Zq7Ab1Cd3Ef5Gh7Jk9Mn0Pq2Rs4Tu6Vw8Xy0Za1";
        var (text, cut, suffix) = StraddledCapture(key);
        Assert.Contains(suffix, text, StringComparison.Ordinal); // The capture really cut inside the key.

        var dropped = HeadTailBuffer.DropCutLines(text, cut);
        var redacted = SecretRedactor.Redact(dropped);

        Assert.DoesNotContain(suffix, redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(key[..10], redacted, StringComparison.Ordinal);
        Assert.Contains("bytes omitted", redacted, StringComparison.Ordinal);
        Assert.EndsWith(LastLine, redacted, StringComparison.Ordinal);
        Assert.StartsWith(new string('a', 99) + "\n", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void DropCutLines_HeadCutMidLine_DropsHeadFragment()
    {
        var head = HeadTailBuffer.DefaultCapacity / 4;
        var buffer = new HeadTailBuffer();
        // One long line crosses the head's end: its kept start is a fragment and goes.
        buffer.Append(Encoding.UTF8.GetBytes("first\n" + new string('h', head) + "\n" + new string('m', 200_000) + "\nend\n"));

        var (text, cut) = buffer.Capture();
        var dropped = HeadTailBuffer.DropCutLines(text, cut);

        Assert.StartsWith("first\n[…", dropped, StringComparison.Ordinal);
        Assert.EndsWith("\nend\n", dropped, StringComparison.Ordinal);
    }

    [Fact]
    public void DropCutLines_ForgedMarkerAlignedAtHeadEnd_RealCutLineStillDropped_M2_22()
    {
        // M2-06 review probe: the child ends the head with a marker without its final line break, so the real marker's
        // leading break completed the forged one, and a search by text dropped the real marker's line instead of the
        // tail's cut line. The cut position comes from the capture now.
        var key = "ghp_" + "Zq7Ab1Cd3Ef5Gh7Jk9Mn0Pq2Rs4Tu6Vw8Xy0Za1";
        var (text, cut, suffix) = StraddledCapture(key, forgedAtHeadEnd: true);
        Assert.Contains("\n[… 5 bytes omitted …]\n[… ", text, StringComparison.Ordinal);
        Assert.Contains(suffix, text, StringComparison.Ordinal);

        var redacted = SecretRedactor.Redact(HeadTailBuffer.DropCutLines(text, cut));

        Assert.DoesNotContain(suffix, redacted, StringComparison.Ordinal);
        Assert.EndsWith(LastLine, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_CutOffsets_FrameTheMarkerAndMatchToText()
    {
        var buffer = new HeadTailBuffer(16);
        buffer.Append(Encoding.UTF8.GetBytes("abcd" + new string('x', 40) + "wxyz0123456\n"));

        var (text, cut) = buffer.Capture();

        Assert.Equal(buffer.ToText(), text);
        Assert.NotNull(cut);
        Assert.Equal("abcd", text[..cut.Value.HeadEnd]);
        Assert.Equal("\n[… 40 bytes omitted …]\n", text[cut.Value.HeadEnd..cut.Value.TailStart]);
        Assert.Equal("wxyz0123456\n", text[cut.Value.TailStart..]);
        Assert.Null(new HeadTailBuffer(16).Capture().Cut);
    }

    [Fact]
    public void DropCutLines_NoCut_Unchanged() =>
        Assert.Equal("a\nb\n[… 5 bytes omitted …]\nc", HeadTailBuffer.DropCutLines("a\nb\n[… 5 bytes omitted …]\nc", null));

    [Fact]
    public void Signature_PortsAfterHostsNormalize_LineNumbersDoNot_DLV034()
    {
        Assert.Equal("connect localhost:<port> and 127.0.0.1:<port> and [::1]:<port> and http://h.test:<port>/x",
            FailureSignature.NormalizeLine("connect localhost:5123 and 127.0.0.1:80 and [::1]:5000 and http://h.test:8080/x"));
        Assert.False(FailureSignature.From(1, false, 0, "at Foo.cs:42").SameAs(FailureSignature.From(1, false, 0, "at Foo.cs:43")));
        Assert.True(FailureSignature.From(1, false, 0, "refused localhost:41234 at 12:01:02")
            .SameAs(FailureSignature.From(1, false, 0, "refused localhost:39011 at 09:00:00")));
    }

    internal const string LastLine = "the last line survives intact.\n";

    /// <summary>
    /// A real <see cref="HeadTailBuffer"/> capture whose tail window starts inside <paramref name="key"/>; also returns the
    /// key's part that falls inside the tail.
    /// </summary>
    internal static (string Text, OutputCut? Cut, string Suffix) StraddledCapture(string key, bool forgedAtHeadEnd = false)
    {
        var tailBytes = HeadTailBuffer.DefaultCapacity - (HeadTailBuffer.DefaultCapacity / 4);
        const int inTail = 19;
        var sb = new StringBuilder();
        if (forgedAtHeadEnd)
        {
            const string forged = "\n[… 5 bytes omitted …]";
            sb.Append('f', (HeadTailBuffer.DefaultCapacity / 4) - Encoding.UTF8.GetByteCount(forged)).Append(forged);
        }
        for (var i = 0; i < 300; i++)
        {
            sb.Append(new string('a', 99)).Append('\n');
        }
        sb.Append("export token ").Append(key).Append('\n');
        var after = tailBytes - inTail - 1; // the tail holds the key's last `inTail` chars, its line break and `after`.
        var filler = after - LastLine.Length;
        for (var i = 0; i < filler / 100; i++)
        {
            sb.Append(new string('z', 99)).Append('\n');
        }
        sb.Append(new string('y', (filler % 100) - 1)).Append('\n').Append(LastLine);
        var buffer = new HeadTailBuffer();
        buffer.Append(Encoding.UTF8.GetBytes(sb.ToString()));
        var (text, cut) = buffer.Capture();
        return (text, cut, key[^inTail..]);
    }

    private static IReadOnlyList<string> Tokens(string entry) => CommandTokenizer.Tokenize(entry).Value;
}
