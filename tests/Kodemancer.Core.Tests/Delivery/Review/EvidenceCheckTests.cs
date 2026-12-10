using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Review;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed class EvidenceCheckTests
{
    private static readonly Dictionary<string, int?> Files = new()
    {
        ["src/app/vote.ts"] = 50,
        ["src/app/logo.png"] = null,
        ["tests/VoteTests.cs"] = 10,
    };

    private static readonly CitedTree Tree = new(Files.Keys, p => Files[p]);

    private static ReviewerVerdict V(IReadOnlyList<CriterionVerdict> criteria, IReadOnlyList<VerdictFinding>? findings = null) =>
        new(ReviewVerdict.Approved, "s", criteria, findings ?? [], [], false, null, false);

    private static CriterionVerdict Met(int id, params EvidenceRef[] refs) => new(id, CriterionStatus.Met, new("evidence", refs));

    private static EvidenceRef R(string path, int? start = null, int? end = null) => new(path, start, end);

    private static VerdictFinding F(string path, int? line) =>
        new("F-01", FindingSeverity.Medium, new(path, line), "d", null, "e", "r", FindingConfidence.High);

    [Fact]
    public void Check_ExistingPathBySuffixAndLineInRange_Clean_DLV055()
    {
        var r = EvidenceCheck.Check(V([Met(1, R("vote.ts", 42)), Met(2, R("./tests\\VoteTests.cs", 1, 10))]), Tree);
        Assert.True(r.Clean);
    }

    [Fact]
    public void Check_MissingPathWithLineAndLinePastEnd_Invalidate_RPL038()
    {
        var r = EvidenceCheck.Check(V([Met(1, R("src/app/ballot.ts", 3), R("vote.ts", 1)), Met(2, R("vote.ts", 10, 51))]), Tree);
        Assert.Equal([1, 2], r.InvalidCriteria);
        Assert.Contains(r.Problems, p => p.Where == "criterion 1" && p.Citation == "src/app/ballot.ts:3");
        Assert.Contains(r.Problems, p => p.Where == "criterion 2" && p.Reason.Contains("past the end", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_NoneOfTheCitedPathsExists_Invalid_RPL038()
    {
        var r = EvidenceCheck.Check(V([Met(1, R("src/missing.ts"), R("docs/nothing.md"))]), Tree);
        Assert.Equal([1], r.InvalidCriteria);
        Assert.Contains("none of the cited files", r.Problems[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_OneMissingWithoutLineAndOneExisting_Clean()
    {
        Assert.True(EvidenceCheck.Check(V([Met(1, R("src/missing.ts"), R("vote.ts"))]), Tree).Clean);
    }

    [Theory]
    [InlineData("https://example.invalid/docs")]
    [InlineData("src/**/*.ts")]
    [InlineData("application/json")]
    [InlineData("127.0.0.1:8080")]
    [InlineData("sha256:0123456789abcdef")]
    [InlineData("org.example:lib:1.0")]
    [InlineData("node@20")]
    [InlineData("/api/votes")]
    public void Check_UrlRouteGlobMimeAndOtherNonPaths_NotChecked_DLV055(string cited)
    {
        Assert.True(EvidenceCheck.Check(V([Met(1, R(cited, 3))]), Tree).Clean);
    }

    [Fact]
    public void Check_MetWithoutRefs_NotChecked_AndUnmetCriteriaAreIgnored()
    {
        var notMet = new CriterionVerdict(2, CriterionStatus.NotMet, new("missing", [R("nowhere.cs", 1)]));
        Assert.True(EvidenceCheck.Check(V([Met(1), notMet]), Tree).Clean);
    }

    [Fact]
    public void Check_LineInsideThePath_IsSplitOff()
    {
        var r = EvidenceCheck.Check(V([Met(1, R("src/app/vote.ts:99"))]), Tree);
        Assert.Equal([1], r.InvalidCriteria);
        Assert.True(EvidenceCheck.Check(V([Met(1, R("src/app/vote.ts:9"))]), Tree).Clean);
    }

    [Theory]
    [InlineData("src/ghost.cs:12:5")]
    [InlineData("src/ghost.cs:L12")]
    [InlineData("src/ghost.cs::Method")]
    [InlineData("ghost.cs:3-9")]
    [InlineData("C:/repo/src/ghost.cs:3")]
    [InlineData("/src/ghost.cs:3")]
    public void Check_EmbeddedLineOrSymbolOnMissingFile_Invalid_ReviewF01(string cited)
    {
        Assert.Equal([1], EvidenceCheck.Check(V([Met(1, R(cited))]), Tree).InvalidCriteria);
    }

    [Theory]
    [InlineData("src/app/vote.ts:12:5")]
    [InlineData("src/app/vote.ts:L12")]
    [InlineData("src/app/vote.ts::Method")]
    [InlineData("vote.ts:3-9")]
    [InlineData("vote.ts:L3-L9")]
    public void Check_EmbeddedLineOrSymbolOnExistingFile_Clean_ReviewF01(string cited)
    {
        Assert.True(EvidenceCheck.Check(V([Met(1, R(cited))]), Tree).Clean);
    }

    [Theory]
    [InlineData("vote.ts", 10, 5)]
    [InlineData("vote.ts", 60, null)]
    [InlineData("vote.ts:0", null, null)]
    [InlineData("vote.ts:40-60", null, null)]
    public void Check_LineZeroStartAfterEndOrStartPastEnd_Invalid(string path, int? start, int? end)
    {
        Assert.Equal([1], EvidenceCheck.Check(V([Met(1, R(path, start, end))]), Tree).InvalidCriteria);
    }

    [Fact]
    public void Check_BinaryFileLine_NotCheckedForLength()
    {
        Assert.True(EvidenceCheck.Check(V([Met(1, R("logo.png", 400))]), Tree).Clean);
    }

    [Fact]
    public void Check_FindingOnMissingFileWithoutLine_IsLegitimate_RPL038()
    {
        Assert.True(EvidenceCheck.Check(V([], [F("src/app/missing.ts", null)]), Tree).Clean);
    }

    [Fact]
    public void Check_FindingWithLinePastEndOrMissingFile_IsAProblemButNoCriterion()
    {
        var r = EvidenceCheck.Check(V([], [F("vote.ts", 80)]), Tree);
        Assert.Empty(r.InvalidCriteria);
        Assert.Equal("finding F-01", Assert.Single(r.Problems).Where);
        Assert.Single(EvidenceCheck.Check(V([], [F("src/app/gone.ts", 2)]), Tree).Problems);
    }

    [Fact]
    public void Check_StepLimitMarker_IsUnverified_LTP005()
    {
        var c = new CriterionVerdict(1, CriterionStatus.Met, new(LoopMessages.UnverifiedStepLimit, []));
        Assert.Equal([1], EvidenceCheck.Check(V([c]), Tree).InvalidCriteria);
    }

    [Fact]
    public void ReAsk_ListsEveryProblemAndSaysUnmatchedIsNotMet()
    {
        var text = EvidenceCheck.ReAsk([new("criterion 1", "a.ts:3", "file does not exist in the reviewed commit")]);
        Assert.Contains("- criterion 1: a.ts:3 (file does not exist", text, StringComparison.Ordinal);
        Assert.Contains("counts as not met", text, StringComparison.Ordinal);
    }
}
