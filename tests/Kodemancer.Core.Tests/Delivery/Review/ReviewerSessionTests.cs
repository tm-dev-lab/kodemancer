using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Git;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed class ReviewerSessionTests : IDisposable
{
    private const string GoodEvidence = """{"text":"Counted in Count.","refs":[{"path":"src/vote.cs","start_line":2}]}""";
    private const string BadEvidence = """{"text":"Counted.","refs":[{"path":"src/ballot.cs","start_line":7}]}""";

    private readonly GitFixture _fx = new();
    private readonly string _worktree;
    private readonly string _base;
    private readonly string _head;

    public ReviewerSessionTests()
    {
        using var raw = _fx.Init();
        var root = GitFixture.Seed(raw, new Dictionary<string, string> { ["README.md"] = "r\n" });
        var task = GitFixture.Commit(raw, new Dictionary<string, string> { ["README.md"] = "r\n", ["src/vote.cs"] = "class Vote\n{\n}\n" }, "task", [root]);
        LibGit2Sharp.Commands.Checkout(raw, raw.Branches["main"], new LibGit2Sharp.CheckoutOptions { CheckoutModifiers = LibGit2Sharp.CheckoutModifiers.Force });
        _worktree = raw.Info.WorkingDirectory;
        _base = root.Sha;
        _head = task.Sha;
    }

    public void Dispose() => _fx.Dispose();

    private static string Verdict(string verdict = "APPROVED", string evidence = GoodEvidence, string findings = "[]") =>
        $$$"""
        {"verdict":"{{{verdict}}}","summary":"s","criteria":[{"id":1,"status":"met","evidence":{{{evidence}}}},{"id":2,"status":"met","evidence":{"text":"Proof output."}}],
         "findings":{{{findings}}},"previous_findings":[],"weakens_checks":false,"flaky_acknowledged":false}
        """;

    private const string MediumFinding =
        """[{"id":"F-01","severity":"MEDIUM","location":{"path":"src/vote.cs"},"description":"d","expected":"e","recommendation":"r","confidence":"high"}]""";

    private ReviewRequest Request(string? testedSha = null, ProofStatus status = ProofStatus.Passed) =>
        new(ReviewFactsTests.Task(), [new("T09", "Later work")], _worktree, _base, ReviewFactsTests.Evidence(testedSha ?? _head, status), "I did it.", [], Tier.Standard);

    private static (ReviewerSession Session, FakeModelBackend Backend) Session(params string[] replies)
    {
        var backend = new FakeModelBackend(replies.Select(r => ScriptedTurn.FromText(r)));
        var model = new ResolvedModel(Tier.Deep, "other", "reviewer-model", null, ProtocolFamily.ChatCompletions, "google", backend);
        return (new ReviewerSession(_ => model), backend);
    }

    [Fact]
    public async Task RunAsync_ValidApprovalWithRealEvidence_ApprovedInOneTurn()
    {
        var (session, backend) = Session(Verdict());
        var r = await session.RunAsync(Request(), default);

        Assert.True(r.Approved, string.Join("; ", r.Errors));
        Assert.Equal(_head, r.ReviewedSha);
        Assert.Equal("reviewer-model", r.ReviewerModel);
        Assert.Equal(1, backend.TurnsPlayed);
        var request = backend.Requests[0];
        Assert.Equal(ReviewerPrompt.Full, request.Messages[0].Text);
        Assert.Contains("$ dotnet test", request.Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("+class Vote", request.Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WithSkills_TheFactsCarryTheReviewersSkillOnly_M3_22k()
    {
        var (session, backend) = Session(Verdict());
        var skills = new[]
        {
            new Core.Delivery.Executor.TaskSkill("vote-build", "Builder text.") { Role = Core.Delivery.Skills.SkillRole.Builder },
            new Core.Delivery.Executor.TaskSkill("vote-review", "Check every vote is counted once.") { Role = Core.Delivery.Skills.SkillRole.Reviewer },
        };
        await session.RunAsync(Request() with { Skills = skills }, default);

        var facts = backend.Requests[0].Messages[1].Text;
        Assert.Contains("## Reviewer skill: vote-review", facts, StringComparison.Ordinal);
        Assert.Contains("counted once", facts, StringComparison.Ordinal);
        Assert.DoesNotContain("Builder text.", facts, StringComparison.Ordinal);
        Assert.Equal(ReviewerPrompt.Full, backend.Requests[0].Messages[0].Text); // the system prompt never carries a skill (RPL-055)
    }

    [Fact]
    public async Task RunAsync_OffersReadOnlyToolsPlusDiffFile_NeverRunCommand_LTP039()
    {
        var (session, backend) = Session(Verdict());
        await session.RunAsync(Request(), default);
        Assert.Equal(["diff_file", "list_dir", "read_file", "search"], backend.Requests[0].Tools.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RunAsync_ReviewerCallsDiffFileAndRunCommand_DiffServedCommandRefused_LTP039()
    {
        var backend = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([new FakeToolCall(null, "diff_file", """{"path":"vote.cs"}"""), new FakeToolCall(null, "run_command", """{"command":"ls"}""")]),
            ScriptedTurn.FromText(Verdict()),
        ]);
        var model = new ResolvedModel(Tier.Deep, "other", "m", null, ProtocolFamily.ChatCompletions, "google", backend);
        var r = await new ReviewerSession(_ => model).RunAsync(Request(), default);

        Assert.True(r.Approved);
        var results = backend.Requests[1].Messages.SelectMany(m => m.Parts.OfType<ToolResultPart>()).ToList();
        Assert.Contains("+class Vote", results[0].Content, StringComparison.Ordinal);
        Assert.True(results[1].IsError);
    }

    [Fact]
    public async Task RunAsync_InvalidThenValid_OneRepair_RPL005()
    {
        var (session, backend) = Session("not json", "```json\n" + Verdict() + "\n```");
        var r = await session.RunAsync(Request(), default);
        Assert.True(r.Approved);
        Assert.Equal(2, backend.TurnsPlayed);
        Assert.Contains("only retry", backend.Requests[1].Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_InvalidTwice_FailedNeverApproved_RPL005()
    {
        var (session, backend) = Session("not json", Verdict(verdict: "APPROVED", findings: MediumFinding.Replace("MEDIUM", "HIGH", StringComparison.Ordinal)));
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewSessionStatus.Failed, r.Status);
        Assert.False(r.Approved);
        Assert.Equal(2, backend.TurnsPlayed);
        Assert.NotEmpty(r.Errors);
    }

    [Fact]
    public async Task RunAsync_BadEvidenceThenFixed_ReAskedOnceAndApproved_DLV055()
    {
        var (session, backend) = Session(Verdict(evidence: BadEvidence), Verdict());
        var r = await session.RunAsync(Request(), default);
        Assert.True(r.Approved);
        Assert.Equal(2, backend.TurnsPlayed);
        Assert.Contains("src/ballot.cs:7", backend.Requests[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.Empty(r.UnverifiedCriteria);
    }

    [Fact]
    public async Task RunAsync_ApprovalWithEvidenceStillInvalid_UnverifiedNotApproved_RPL038()
    {
        var (session, backend) = Session(Verdict(evidence: BadEvidence), Verdict(evidence: BadEvidence));
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewSessionStatus.Unverified, r.Status);
        Assert.False(r.Approved);
        Assert.Equal([1], r.UnverifiedCriteria);
        Assert.Contains(r.Errors, e => e.Code == VerdictCodes.CriterionNotMet);
        Assert.Equal(2, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_FindingOnRenamedOldPath_CountsAsChangedAndBlocks()
    {
        using var raw = _fx.Init("renamed");
        var body = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"line {i}")) + "\n";
        var root = GitFixture.Seed(raw, new Dictionary<string, string> { ["src/old.cs"] = body });
        var task = GitFixture.Commit(raw, new Dictionary<string, string> { ["src/new.cs"] = body, ["src/vote.cs"] = "a\nb\n" }, "rename", [root]);
        LibGit2Sharp.Commands.Checkout(raw, raw.Branches["main"], new LibGit2Sharp.CheckoutOptions { CheckoutModifiers = LibGit2Sharp.CheckoutModifiers.Force });
        var request = Request() with { WorktreePath = raw.Info.WorkingDirectory, BaseTip = root.Sha, Evidence = ReviewFactsTests.Evidence(task.Sha) };
        var (session, _) = Session(Verdict("CHANGES_REQUESTED", findings: MediumFinding.Replace("src/vote.cs", "src/old.cs", StringComparison.Ordinal)));

        var r = await session.RunAsync(request, default);

        Assert.Equal(ReviewVerdict.ChangesRequested, r.Outcome!.EffectiveVerdict);
        Assert.Equal("F-01", Assert.Single(r.Outcome.Blocking).Id); // not demoted as "outside the diff"
    }

    [Fact]
    public async Task RunAsync_ChangesRequestedWithEvidenceStillInvalid_ReviewedAndCriterionNotMet_RPL038()
    {
        var reply = Verdict("CHANGES_REQUESTED", BadEvidence, MediumFinding);
        var (session, _) = Session(reply, reply);
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewSessionStatus.Reviewed, r.Status);
        Assert.Equal(ReviewVerdict.ChangesRequested, r.Outcome!.EffectiveVerdict);
        Assert.Equal([1], r.UnverifiedCriteria);
    }

    [Fact]
    public async Task RunAsync_ReAskAnswerInvalidAfterRepairSpent_Failed()
    {
        var (session, backend) = Session("{", Verdict(evidence: BadEvidence), "still not json");
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewSessionStatus.Failed, r.Status);
        Assert.Equal(3, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ReAskAnswerInvalidWithRepairLeft_RepairedThenApproved()
    {
        var (session, backend) = Session(Verdict(evidence: BadEvidence), "oops", Verdict());
        var r = await session.RunAsync(Request(), default);
        Assert.True(r.Approved);
        Assert.Equal(3, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_HeadIsNotTheTestedCommit_EvidenceStaleWithoutModelCall()
    {
        var (session, backend) = Session(Verdict());
        var r = await session.RunAsync(Request(testedSha: _base), default);
        Assert.Equal(ReviewCodes.EvidenceStale, Assert.Single(r.Errors).Code);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ProofNotPassed_Refused()
    {
        var (session, backend) = Session(Verdict());
        var r = await session.RunAsync(Request(status: ProofStatus.Failed), default);
        Assert.Equal(ReviewCodes.ProofNotPassed, Assert.Single(r.Errors).Code);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_NoReviewerOfAnotherLab_ReviewerUnavailable_RPL012()
    {
        var session = new ReviewerSession(_ => new BindingError("review_same_lab", "openai"));
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewCodes.ReviewerUnavailable, Assert.Single(r.Errors).Code);
        Assert.Contains("review_same_lab", r.Errors[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ProviderFails_FailedReviewStopped()
    {
        var backend = new FakeModelBackend([ScriptedTurn.FromError(new ProviderError.InvalidConfig("boom"))]);
        var model = new ResolvedModel(Tier.Deep, "other", "m", null, ProtocolFamily.ChatCompletions, "google", backend);
        var r = await new ReviewerSession(_ => model).RunAsync(Request(), default);
        Assert.Equal(ReviewCodes.ReviewStopped, Assert.Single(r.Errors).Code);
        Assert.False(r.Approved);
    }

    [Fact]
    public async Task RunAsync_CostCapWithUnpricedModel_ReviewerUnavailableWithoutModelCall()
    {
        var backend = new FakeModelBackend([ScriptedTurn.FromText(Verdict())]);
        var model = new ResolvedModel(Tier.Deep, "other", "m", null, ProtocolFamily.ChatCompletions, "google", backend);
        var session = new ReviewerSession(_ => model, new ReviewSessionOptions { Budget = new(MaxUsd: 1m) });
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewCodes.ReviewerUnavailable, Assert.Single(r.Errors).Code);
        Assert.Contains("pricing_unknown", r.Errors[0].Detail, StringComparison.Ordinal);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_BudgetSpentByFirstTurn_RepairRefusedAndNotApproved()
    {
        var backend = new FakeModelBackend([ScriptedTurn.FromText("not json", new Usage(15_000, 900, 0, 0, null)), ScriptedTurn.FromText(Verdict())]);
        var model = new ResolvedModel(Tier.Deep, "other", "m", null, ProtocolFamily.ChatCompletions, "google", backend);
        var session = new ReviewerSession(_ => model, new ReviewSessionOptions { Budget = new(MaxTokens: 20_000) });
        var r = await session.RunAsync(Request(), default);
        Assert.Equal(ReviewCodes.ReviewBudget, Assert.Single(r.Errors).Code);
        Assert.False(r.Approved);
        Assert.Equal(1, backend.TurnsPlayed);
        Assert.Equal(15_900u, r.Usage.PromptTokens + r.Usage.CompletionTokens);
    }
}
