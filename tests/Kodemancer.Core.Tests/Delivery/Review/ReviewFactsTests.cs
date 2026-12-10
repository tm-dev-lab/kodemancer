using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed class ReviewFactsTests
{
    internal static TaskDocument Task(params string[] criteria) =>
        new("T02", "Vote counting", [], ["src/**"], TaskTier.Complex, [], ["dotnet test"], [], "Count the votes.",
            criteria.Length == 0 ? ["Votes are counted.", "Errors are coded."] : criteria, []);

    internal static ProofEvidence Evidence(string sha, ProofStatus status = ProofStatus.Passed, IReadOnlyList<ProofWarning>? warnings = null) => new()
    {
        TestedSha = sha,
        ProofHash = "h",
        Proof = ["dotnet test"],
        TestedAt = DateTimeOffset.UnixEpoch,
        Status = status,
        Runs = [new(0, new("dotnet test", 0, false, 1200, "Passed! 12 tests"), false, false)],
        Warnings = warnings ?? [],
    };

    private static FileDiff D(string path, int bytes) => new(path, null, "modified", 1, 0, false, "diff --git " + new string('x', bytes));

    private static ReviewFacts Build(IReadOnlyList<FileDiff> diff, int budget = 1000, string? claims = null, IReadOnlyList<Finding>? open = null,
        ProofEvidence? evidence = null) =>
        ReviewFactsBuilder.Build(new(Task(), [new("T01", "Ballot model"), new("T03", "Report")], new string('b', 40), new string('a', 40),
            diff, evidence ?? Evidence(new string('a', 40)), claims, open ?? [], budget));

    [Fact]
    public void Build_DiffOverBudget_SmallestFirstAndOmittedListed_DLV050()
    {
        var facts = Build([D("big.cs", 600), D("mid.cs", 300), D("small.cs", 100), D("tiny.cs", 10)], budget: 300);
        Assert.Equal(["big.cs", "mid.cs"], facts.Omitted);
        Assert.Contains("Omitted (ask with diff_file): big.cs, mid.cs", facts.Text, StringComparison.Ordinal);
        Assert.Contains("modified big.cs: +1 -0, 611 bytes", facts.Text, StringComparison.Ordinal); // every file in the stat list
        Assert.DoesNotContain(new string('x', 300), facts.Text, StringComparison.Ordinal); // omitted whole, never cut
        Assert.Contains(new string('x', 100), facts.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_BinaryFile_InStatOnlyAndNeverOmitted()
    {
        var facts = Build([new("logo.png", null, "added", 0, 0, true, "")]);
        Assert.Contains("added logo.png: binary", facts.Text, StringComparison.Ordinal);
        Assert.Empty(facts.Omitted);
    }

    [Fact]
    public void Build_ProofIsCommandPlusAppOutput_RPL042()
    {
        var text = Build([]).Text;
        Assert.Contains("$ dotnet test\nPassed! 12 tests\n(exit 0, 1200 ms)", text, StringComparison.Ordinal);
        Assert.Contains(ReviewFactsBuilder.ProofIsEvidence, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_FlakyAndWarnings_AreShown()
    {
        var evidence = Evidence(new string('a', 40), ProofStatus.PassedFlaky, [new(ProofCodes.Flaky, 0, "failed once")]);
        var text = Build([], evidence: evidence).Text;
        Assert.Contains("Warning flaky (entry 1): failed once", text, StringComparison.Ordinal);
        Assert.Contains("flaky_acknowledged: true", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ClaimsLabelledOtherTasksOutOfScopeAndOpenFindings_RPL043()
    {
        var open = new Finding("F-01", FindingSeverity.High, "src/A.cs:3", "Crash.", "No crash.", "Fix.", FindingStatus.Open);
        var text = Build([], claims: "All criteria met.", open: [open]).Text;
        Assert.Contains("## Executor claims (claims to verify, not evidence)\nAll criteria met.", text, StringComparison.Ordinal);
        Assert.Contains("out of scope", text, StringComparison.Ordinal);
        Assert.Contains("- T03: Report", text, StringComparison.Ordinal);
        Assert.Contains("- F-01 [HIGH] src/A.cs:3: Crash.", text, StringComparison.Ordinal);
        Assert.Contains("1. Votes are counted.\n2. Errors are coded.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiffFile_PagesLongPatchAndRefusesUnknownPath()
    {
        var lines = string.Join('\n', Enumerable.Range(1, 2000).Select(i => $"+line {i}"));
        var tool = new DiffFileTool([new("src/big.cs", null, "added", 2000, 0, false, lines), new("logo.png", null, "added", 0, 0, true, "")]);
        var ctx = ToolContext.ForWorkspace(Path.GetTempPath());
        var first = await tool.ExecuteAsync(Args("""{"path":"big.cs"}"""), ctx, default);
        Assert.StartsWith("+line 1\n", first.Content, StringComparison.Ordinal);
        Assert.True(first.Content.Length <= DiffFileTool.PageBytes + 100);
        var next = System.Text.RegularExpressions.Regex.Match(first.Content, @"start_line (\d+)").Groups[1].Value;
        var second = await tool.ExecuteAsync(Args($$"""{"path":"src/big.cs","start_line":{{next}}}"""), ctx, default);
        Assert.StartsWith($"+line {next}\n", second.Content, StringComparison.Ordinal);
        Assert.True((await tool.ExecuteAsync(Args("""{"path":"other.cs"}"""), ctx, default)).IsError);
        Assert.Contains("binary", (await tool.ExecuteAsync(Args("""{"path":"logo.png"}"""), ctx, default)).Content, StringComparison.Ordinal);
        Assert.True(tool.IsReadOnly);
    }

    [Fact]
    public async Task DiffFile_ExactPathWinsOverSuffix_ReviewF02()
    {
        var tool = new DiffFileTool([new("x/a/b.cs", null, "added", 1, 0, false, "+outer"), new("a/b.cs", null, "added", 1, 0, false, "+inner")]);
        var ctx = ToolContext.ForWorkspace(Path.GetTempPath());
        Assert.StartsWith("+inner", (await tool.ExecuteAsync(Args("""{"path":"a/b.cs"}"""), ctx, default)).Content, StringComparison.Ordinal);
        Assert.StartsWith("+inner", (await tool.ExecuteAsync(Args("""{"path":"A/B.cs"}"""), ctx, default)).Content, StringComparison.Ordinal);
        Assert.StartsWith("+outer", (await tool.ExecuteAsync(Args("""{"path":"x/a/b.cs"}"""), ctx, default)).Content, StringComparison.Ordinal);
        Assert.True((await tool.ExecuteAsync(Args("""{"path":"b.cs"}"""), ctx, default)).IsError); // ambiguous suffix
    }

    [Fact]
    public void Build_StoredAndModelText_RedactedFailClosed_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        var open = new Finding("F-01", FindingSeverity.High, "src/A.cs:3", "Leaks " + key, "No " + key, "Fix.", FindingStatus.Open);
        var text = Build([], claims: "Used " + key, open: [open]).Text;
        Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        Assert.Contains("Used [REDACTED]", text, StringComparison.Ordinal);

        var withheld = ReviewFactsBuilder.Build(new(Task(), [], new string('b', 40), new string('a', 40), [], Evidence(new string('a', 40)),
            "Used " + key, [open], 1000), _ => throw new System.Text.RegularExpressions.RegexMatchTimeoutException()).Text;
        Assert.DoesNotContain(key, withheld, StringComparison.Ordinal);
        Assert.Contains(ProofRunner.Unredactable, withheld, StringComparison.Ordinal);
    }

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement;
}
