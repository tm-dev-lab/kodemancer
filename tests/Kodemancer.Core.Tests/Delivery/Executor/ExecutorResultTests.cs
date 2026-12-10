using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Review;

namespace Kodemancer.Core.Tests.Delivery.Executor;

/// <summary>RPL-004 schema and the RPL-020 a-c gate, both pure.</summary>
public sealed class ExecutorResultTests
{
    internal const string Valid = """
        {"criteria":[{"id":1,"status":"met","evidence":["reads: src/a.txt:3"]},{"id":2,"status":"partial","evidence":[]}],
         "finding_responses":[{"id":"F-01","response":"contested","reason":"incorrect","evidence":"the input is never empty"}],
         "warnings":["assumes UTF-8"],"summary":"done"}
        """;

    private static readonly ResultExpectations Expect = new(2, ["F-01"], new HashSet<string>());

    private static Kodemancer.Core.Models.Result<ExecutorResult, IReadOnlyList<DeliveryError>> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ExecutorResult.Parse(doc.RootElement);
    }

    private static IEnumerable<string> Codes(string json) => Parse(json).Error.Select(e => e.Code);

    [Fact]
    public void Parse_Valid_ReadsClaimsAnswersAndWarnings_RPL004()
    {
        var r = Parse(Valid).Value;

        Assert.Equal([1, 2], r.Criteria.Select(c => c.Id));
        Assert.Equal(["reads: src/a.txt:3"], r.Criteria[0].Evidence);
        Assert.Equal(ClaimStatus.Partial, r.Criteria[1].Status);
        Assert.Equal(new FindingResponse("F-01", FindingAnswer.Contested, ContestReason.Incorrect, "the input is never empty"), r.FindingResponses[0]);
        Assert.Equal(["assumes UTF-8"], r.Warnings);
        Assert.Null(r.NeedsScope);
        Assert.Null(r.Question);
    }

    [Fact]
    public void Parse_TypedAsks_AreRead_Q9()
    {
        var r = Parse("""
            {"criteria":[],"finding_responses":[],"warnings":[],"summary":"blocked",
             "needs_scope":{"paths":["docs/x.md"],"reason":"the doc must change"},"question":{"text":"A or B?","options":["A","B"]}}
            """).Value;

        Assert.Equal(["docs/x.md"], r.NeedsScope!.Paths);
        Assert.Equal(["A", "B"], r.Question!.Options);
    }

    [Theory]
    [InlineData("""{"criteria":[],"finding_responses":[],"warnings":[],"summary":"s","extra":1}""", DeliveryCodes.UnknownField)]
    [InlineData("""{"criteria":[],"finding_responses":[],"warnings":[]}""", DeliveryCodes.MissingField)]
    [InlineData("""{"criteria":[{"id":"1","status":"met","evidence":[]}],"finding_responses":[],"warnings":[],"summary":"s"}""", DeliveryCodes.WrongType)]
    [InlineData("""{"criteria":[{"id":1,"status":"done","evidence":[]}],"finding_responses":[],"warnings":[],"summary":"s"}""", VerdictCodes.UnknownValue)]
    [InlineData("""{"criteria":[],"finding_responses":[{"id":"F","response":"contested","evidence":"e"}],"warnings":[],"summary":"s"}""", DeliveryCodes.MissingField)]
    [InlineData("""{"criteria":[],"finding_responses":[{"id":"F","response":"fixed","reason":"incorrect","evidence":"e"}],"warnings":[],"summary":"s"}""", DeliveryCodes.UnknownField)]
    [InlineData("""{"criteria":[],"finding_responses":[],"warnings":[1],"summary":"s"}""", DeliveryCodes.WrongType)]
    [InlineData("""{"criteria":[],"finding_responses":[],"warnings":[],"summary":"s","needs_scope":{"paths":[],"reason":"r"}}""", VerdictCodes.EmptyField)]
    [InlineData("""{"criteria":[],"finding_responses":[],"warnings":[],"summary":"s","summary":"t"}""", VerdictCodes.DuplicateField)]
    [InlineData("""{"criteria":[{"id":1,"status":"met","evidence":["a"]},{"id":1,"status":"not_met","evidence":[]}],"finding_responses":[],"warnings":[],"summary":"s"}""", DeliveryCodes.DuplicateId)]
    [InlineData("""{"criteria":[],"finding_responses":[{"id":"F","response":"fixed","evidence":"e"},{"id":"F","response":"test_added","evidence":"t"}],"warnings":[],"summary":"s"}""", DeliveryCodes.DuplicateId)]
    public void Parse_Invalid_IsCoded(string json, string code)
    {
        Assert.Contains(code, Codes(json));
    }

    [Fact]
    public void Gaps_CompleteResultWithDiff_IsEmpty_RPL020()
    {
        var r = Parse(Valid).Value;

        Assert.Empty(ExecutorChecks.Gaps(r, Expect, hasDiff: true));
    }

    [Fact]
    public void Gaps_NoResult_AsksForSubmitResult()
    {
        Assert.Contains("submit_result", Assert.Single(ExecutorChecks.Gaps(null, Expect, hasDiff: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void Gaps_MissingCriterionAndMetWithoutEvidence_RPL020a()
    {
        var r = Parse(Valid).Value with { Criteria = [new CriterionClaim(1, ClaimStatus.Met, []), new CriterionClaim(7, ClaimStatus.Met, ["x"])] };

        var gaps = ExecutorChecks.Gaps(r, Expect, hasDiff: true);

        Assert.Contains(gaps, g => g.StartsWith("criteria 2 have no entry", StringComparison.Ordinal));
        Assert.Contains("criterion 1 is met but cites no file:line or test (RPL-020 a)", gaps);
        Assert.Contains("criterion 7 does not exist", gaps);
    }

    [Fact]
    public void Gaps_UnansweredUnknownAndRecontestedFindings_RPL020b()
    {
        var r = Parse(Valid).Value with { FindingResponses = [new FindingResponse("F-09", FindingAnswer.Fixed, null, "x")] };
        Assert.Contains("open finding F-01 has no response (RPL-020 b)", ExecutorChecks.Gaps(r, Expect, true));
        Assert.Contains("finding F-09 is not an open finding", ExecutorChecks.Gaps(r, Expect, true));

        var again = ExecutorChecks.Gaps(Parse(Valid).Value, Expect with { ContestedBefore = new HashSet<string> { "F-01" } }, true);
        Assert.Contains(again, g => g.StartsWith("finding F-01 was already contested once", StringComparison.Ordinal));
    }

    [Fact]
    public void Gaps_NoDiff_RPL020c()
    {
        Assert.Contains("the branch has no change outside .kodemancer/ (RPL-020 c)", ExecutorChecks.Gaps(Parse(Valid).Value, Expect, hasDiff: false));
    }

    [Fact]
    public void Gaps_NeedsScopeOrQuestion_HasNoGaps_Q9()
    {
        var empty = new ExecutorResult([], [], [], "s", new ScopeRequest(["x"], "r"), null);

        Assert.Empty(ExecutorChecks.Gaps(empty, Expect, hasDiff: false));
        Assert.Empty(ExecutorChecks.Gaps(empty with { NeedsScope = null, Question = new("q", []) }, Expect, hasDiff: false));
    }
}
