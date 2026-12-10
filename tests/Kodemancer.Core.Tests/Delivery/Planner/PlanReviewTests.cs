using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Planner;

public sealed partial class PlanReviewTests : IDisposable
{
    private const string OneIssue = """{"issues":[{"task":"T01","kind":"scope","text":"Out of scope.","ref":null,"new_argument":false}]}""";

    private readonly TempWorkspace _ws = new();
    private readonly List<Tier> _reviewerTiers = [];

    public void Dispose() => _ws.Dispose();

    private static string Issues(int n) =>
        "{\"issues\":[" + string.Join(',', Enumerable.Repeat("""{"task":null,"kind":"too_large","text":"t","ref":"P1","new_argument":true}""", n)) + "]}";

    private static ScriptedTurn WritePlan() =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, "write_plan", JsonSerializer.Serialize(WritePlanToolTests.Plan(WritePlanToolTests.Task())))]);

    [Fact]
    public void Parse_PromptExample_IsValid_RPL007()
    {
        var r = PlanReviewParser.Parse(PlanReviewPrompt.Example);
        Assert.True(r.IsSuccess);
        Assert.Equal([PlanIssueKind.MissingDependency, PlanIssueKind.UncoveredCriterion], r.Value.Select(i => i.Kind));
        Assert.Null(r.Value[1].Task);
    }

    [Fact]
    public void Parse_EmptyListAndEight_Valid_NineRejected_RPL007()
    {
        Assert.Empty(PlanReviewParser.Parse("""{"issues":[]}""").Value);
        Assert.Equal(8, PlanReviewParser.Parse(Issues(8)).Value.Count);
        Assert.Equal(PlanReviewCodes.TooManyIssues, PlanReviewParser.Parse(Issues(9)).Error.Single().Code);
    }

    [Theory]
    [InlineData("""{"issues":[{"task":null,"kind":"style","text":"t","ref":null,"new_argument":true}]}""", VerdictCodes.UnknownValue)]
    [InlineData("""{"issues":[{"task":null,"kind":"scope","text":"t","ref":null,"new_argument":"yes"}]}""", DeliveryCodes.WrongType)]
    [InlineData("""{"issues":[{"task":null,"kind":"scope","text":"t","ref":null,"new_argument":true,"x":1}]}""", DeliveryCodes.UnknownField)]
    [InlineData("""{"issues":[],"issues":[]}""", VerdictCodes.DuplicateField)]
    [InlineData("""{"issues":[{"task":null,"kind":"scope","text":"t","ref":null}]}""", DeliveryCodes.MissingField)]
    [InlineData("""{"issues":[{"task":3,"kind":"scope","text":"t","ref":null,"new_argument":true}]}""", DeliveryCodes.WrongType)]
    [InlineData("not json", VerdictCodes.InvalidJson)]
    public void Parse_InvalidShape_CodedError_RPL005(string json, string code) =>
        Assert.Contains(PlanReviewParser.Parse(json).Error, e => e.Code == code);

    [Fact]
    public void Prompt_AtMost60Lines_NoCapsNoTechnologyNames_RPL060()
    {
        Assert.True(PlanReviewPrompt.Full.Split('\n').Length <= 60);
        Assert.Equal(["JSON"], CapsWord().Matches(PlanReviewPrompt.Full).Select(m => m.Value).Distinct());
        foreach (var banned in new[] { "npm", "dotnet", "pytest", "cargo", "python", "java", "node", "gradle", "maven", "run_command" })
            Assert.DoesNotContain(banned, PlanReviewPrompt.Full, StringComparison.OrdinalIgnoreCase);
    }

    private (PlannerSession Session, FakeModelBackend Planner, FakeModelBackend Reviewer) Session(bool review, params string[] reviewReplies)
    {
        var planner = new FakeModelBackend([WritePlan(), ScriptedTurn.FromText("Plan written.")]);
        var reviewer = new FakeModelBackend(reviewReplies.Select(r => ScriptedTurn.FromText(r)));
        var plannerModel = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", planner);
        var reviewerModel = new ResolvedModel(Tier.Deep, "other", "reviewer-model", null, ProtocolFamily.ChatCompletions, "other-lab", reviewer);
        var options = new PlannerOptions { PlanReview = review ? new PlanReviewer(t => { _reviewerTiers.Add(t); return reviewerModel; }) : null };
        return (new PlannerSession(_ => plannerModel, options), planner, reviewer);
    }

    private PlannerRequest Request() => new(_ws.Root, "S1", "Add report export.");

    private string SpendLog() => File.ReadAllText(new DeliveryPaths(_ws.Root).SpendFile("S1"));

    [Fact]
    public async Task RunAsync_Off_NoReviewRunsNothingSpent_Q11()
    {
        var (session, _, reviewer) = Session(false, OneIssue);
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Null(r.Review);
        Assert.Equal(0, reviewer.TurnsPlayed);
        Assert.DoesNotContain("plan_reviewer", SpendLog(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_On_OnePassCrossLabReadOnly_IssuesAttachedAndAdvisory_Q11_RPL012()
    {
        var (session, planner, reviewer) = Session(true, OneIssue);
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.True(r.Report!.CanApprove);
        Assert.Equal([Tier.Deep], _reviewerTiers);
        Assert.Equal(PlanIssueKind.Scope, r.Review!.Issues.Single().Kind);
        Assert.Empty(r.Review.Errors);
        Assert.Equal(2, planner.TurnsPlayed);
        Assert.Equal(1, reviewer.TurnsPlayed);
        Assert.Equal(PlanReviewPrompt.Full, reviewer.Requests[0].Messages[0].Text);
        Assert.Contains("## Task file T01.md", reviewer.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(["list_dir", "read_file", "search"], reviewer.Requests[0].Tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Contains("plan_reviewer", SpendLog(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_InvalidThenFixed_OneRepair_RPL005()
    {
        var (session, _, reviewer) = Session(true, """{"issues":[{"kind":"style"}]}""", "```json\n" + OneIssue + "\n```");
        var r = await session.RunAsync(Request(), default);
        Assert.Single(r.Review!.Issues);
        Assert.Equal(2, reviewer.TurnsPlayed);
        Assert.Contains("unknown_value", reviewer.Requests[1].Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_InvalidTwice_ErrorsButStillPlanned_NoMoreTurns_Q11()
    {
        var (session, _, reviewer) = Session(true, "nope", "still nope", OneIssue);
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Empty(r.Review!.Issues);
        Assert.Equal(VerdictCodes.InvalidJson, r.Review.Errors.Single().Code);
        Assert.Equal(2, reviewer.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ReviewerUnavailable_CodedResult_PlanStillPlanned()
    {
        var plannerModel = new ResolvedModel(Tier.Deep, "deep", "m", null, ProtocolFamily.ChatCompletions, "lab", new FakeModelBackend([WritePlan(), ScriptedTurn.FromText("ok")]));
        var reviewer = new PlanReviewer(_ => Result.Fail<ResolvedModel, BindingError>(new BindingError("no_cross_lab", "Deep")));
        var r = await new PlannerSession(_ => plannerModel, new() { PlanReview = reviewer }).RunAsync(Request(), default);
        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(ReviewCodes.ReviewerUnavailable, r.Review!.Errors.Single().Code);
    }

    [Fact]
    public void Facts_SecretInThePlan_IsRedacted_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        _ws.Write(".kodemancer/specs/S1/spec.md", "spec " + key);
        _ws.Write(".kodemancer/specs/S1/tasks/T01.md", "task");
        var facts = PlanReviewer.Facts(new DeliveryPaths(_ws.Root), "S1");
        Assert.DoesNotContain(key, facts, StringComparison.Ordinal);
        Assert.Contains("## Task file T01.md", facts, StringComparison.Ordinal);
    }

    private PlanReviewer Direct(params string[] replies)
    {
        var backend = new FakeModelBackend(replies.Select(r => ScriptedTurn.FromText(r)));
        var model = new ResolvedModel(Tier.Standard, "other", "reviewer-model", null, ProtocolFamily.ChatCompletions, "other-lab", backend);
        _ws.Write(".kodemancer/specs/S1/spec.md", "spec");
        _ws.Write(".kodemancer/specs/S1/tasks/T01.md", "task");
        return new PlanReviewer(_ => model);
    }

    [Fact]
    public async Task RunAsync_SpendFileBlocked_SpendErrorReported_F01()
    {
        var reviewer = Direct(OneIssue);
        var paths = new DeliveryPaths(_ws.Root);
        Directory.CreateDirectory(paths.SpendFile("S1"));
        var r = await reviewer.RunAsync(paths, "S1", Tier.Deep, () => DateTimeOffset.UnixEpoch, default);
        Assert.NotNull(r.SpendError);
        Assert.Single(r.Issues);
    }

    [Fact]
    public async Task RunAsync_TaskNotInPlan_DroppedToNullWithWarning_SecretsInTaskAndRefRedacted_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        var reply = $$"""{"issues":[{"task":"T07","kind":"scope","text":"t","ref":"{{key}}","new_argument":true},{"task":"T01","kind":"scope","text":"t","ref":null,"new_argument":true}]}""";
        var r = await Direct(reply).RunAsync(new DeliveryPaths(_ws.Root), "S1", Tier.Deep, () => DateTimeOffset.UnixEpoch, default);
        Assert.Empty(r.Errors);
        Assert.Equal([null, "T01"], r.Issues.Select(i => i.Task));
        Assert.DoesNotContain(key, r.Issues[0].Ref!, StringComparison.Ordinal);
        Assert.Equal(PlanReviewCodes.UnknownTask, r.Warnings.Single().Code);
    }

    [GeneratedRegex(@"\b[A-Z][A-Z_-]{2,}\b")]
    private static partial Regex CapsWord();
}
