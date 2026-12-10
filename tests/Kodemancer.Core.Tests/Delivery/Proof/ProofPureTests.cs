using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;

namespace Kodemancer.Core.Tests.Delivery.Proof;

public sealed class ProofPureTests
{
    [Theory]
    [InlineData("dotnet test && echo ok", "&&")]
    [InlineData("npm test || true", "||")]
    [InlineData("a; b", ";")]
    [InlineData("a | b", "|")]
    [InlineData("a > out.txt", ">")]
    [InlineData("a < in.txt", "<")]
    [InlineData("a &", "&")]
    [InlineData("echo `id`", "`")]
    [InlineData("a\nb", "line break")]
    public void ShellOperator_Unquoted_IsFound(string entry, string expected) =>
        Assert.Equal(expected, ProofEntryCheck.ShellOperator(entry));

    [Theory]
    [InlineData("dotnet test --filter \"A|B\"")]
    [InlineData("pytest -k 'a and not b;c'")]
    [InlineData("cargo test --lib runs::")]
    public void ShellOperator_QuotedOrAbsent_IsNull(string entry) => Assert.Null(ProofEntryCheck.ShellOperator(entry));

    [Fact]
    public void Signature_TimingTempGuidAndAddressNoise_CompareEqual_DLV034()
    {
        var a = "FAIL Suite.Case took 1.2s at 2026-12-10T10:00:01Z\nfile /tmp/abc123/x.txt\nid 0b5c1f7e-6a1d-4a43-9d38-2f0d3a52a8d1 at 0x7ffd1234\n"
            + @"C:\Users\me\AppData\Local\Temp\km-1\out.log 12:01:02.345";
        var b = "FAIL Suite.Case took 0.9s at 2026-12-11T23:59:59Z\nfile /tmp/zz9/x.txt\nid 9f1e2d3c-1111-2222-3333-444455556666 at 0x0abc\n"
            + @"C:\Users\me\AppData\Local\Temp\km-2\out.log 09:00:00.001";

        var sa = FailureSignature.From(1, false, 0, a);
        var sb = FailureSignature.From(1, false, 0, b);

        Assert.True(sa.SameAs(sb), string.Join(" / ", sa.Lines) + " vs " + string.Join(" / ", sb.Lines));
    }

    [Fact]
    public void Signature_DifferentExitEntryOrLine_CompareDifferent_DLV034()
    {
        var baseSig = FailureSignature.From(1, false, 0, "assert 1 == 2");

        Assert.False(baseSig.SameAs(FailureSignature.From(2, false, 0, "assert 1 == 2")));
        Assert.False(baseSig.SameAs(FailureSignature.From(1, false, 1, "assert 1 == 2")));
        Assert.False(baseSig.SameAs(FailureSignature.From(1, false, 0, "assert 1 == 3")));
        Assert.False(baseSig.SameAs(FailureSignature.From(null, true, 0, "assert 1 == 2")));
        Assert.False(baseSig.SameAs(null));
    }

    [Fact]
    public void Signature_LongOutput_KeepsLastNonEmptyLines()
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 50).Select(i => "line " + i));

        var lines = FailureSignature.NormalizeLines(text);

        Assert.Equal(FailureSignature.MaxLines, lines.Count);
        Assert.Equal("line 49", lines[^1]);
    }

    [Fact]
    public void Signature_Timeout_DropsExitCode()
    {
        var s = FailureSignature.From(137, true, 2, "x");

        Assert.Null(s.ExitCode);
        Assert.True(s.TimedOut);
        Assert.Equal(2, s.EntryIndex);
    }

    [Fact]
    public void Decide_Passed_GoesToReview()
    {
        Assert.Equal(ProofNextStep.Review, ProofCyclePolicy.Decide(Evidence(ProofStatus.Passed), 3, null).Step);
        Assert.Equal(ProofNextStep.Review, ProofCyclePolicy.Decide(Evidence(ProofStatus.PassedFlaky), 1, null).Step);
    }

    [Fact]
    public void Decide_FirstFailure_RetriesExecutor()
    {
        var d = ProofCyclePolicy.Decide(Failed("a"), 1, null);

        Assert.Equal(ProofNextStep.RetryExecutor, d.Step);
        Assert.Null(d.Block);
    }

    [Fact]
    public void Decide_SameFailureTwice_BlocksWithNoProgress_DLV035()
    {
        var d = ProofCyclePolicy.Decide(Failed("a"), 2, Failed("a").Failure);

        Assert.Equal(ProofNextStep.Blocked, d.Step);
        Assert.Equal(ProofCodes.TestsFailed, d.Block!.Code);
        Assert.Equal(BlockClass.Quality, d.Block.Class);
        Assert.Contains("no progress", d.Block.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_ThirdDifferentFailure_BlocksTestsFailed_DLV033()
    {
        Assert.Equal(ProofNextStep.RetryExecutor, ProofCyclePolicy.Decide(Failed("b"), 2, Failed("a").Failure).Step);

        var d = ProofCyclePolicy.Decide(Failed("c"), 3, Failed("b").Failure);

        Assert.Equal(ProofNextStep.Blocked, d.Step);
        Assert.Equal("tests failed 3 times", d.Block!.Detail);
    }

    [Fact]
    public void Decide_MissingProgram_BlocksEnvironmental_DLV039()
    {
        var e = Evidence(ProofStatus.MissingProgram) with
        {
            Problem = new BlockInfo(ProofCodes.MissingProgram, BlockClass.Environmental, "program `x`"),
        };

        var d = ProofCyclePolicy.Decide(e, 1, null);

        Assert.Equal(ProofNextStep.Blocked, d.Step);
        Assert.Equal(BlockClass.Environmental, d.Block!.Class);
        Assert.Equal(ProofCodes.MissingProgram, d.Block.Code);
    }

    private static ProofEvidence Failed(string line) =>
        Evidence(ProofStatus.Failed) with { Failure = FailureSignature.From(1, false, 0, line) };

    private static ProofEvidence Evidence(ProofStatus status) => new()
    {
        TestedSha = "abc",
        ProofHash = "h",
        Proof = ["t"],
        TestedAt = DateTimeOffset.UnixEpoch,
        Status = status,
        Runs = [],
    };
}
