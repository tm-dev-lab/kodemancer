using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Skills;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22k through the runner: the builder's session gets only builder skills, the reviewer only reviewer skills, the final
/// check the feature's reviewer skills; a skill whose bytes are not the approved ones waits for approval (DLV-005, RPL-055).
/// </summary>
public sealed class SkillRoleRunTests : IDisposable
{
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1") with { Skills = ["api-build", "api-review"] };

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    private static readonly TaskSkill Builder = new("api-build", "Write handlers under src/api.") { Role = SkillRole.Builder, Hash = "b1" };
    private static readonly TaskSkill Reviewer = new("api-review", "Check every handler validates input.") { Role = SkillRole.Reviewer, Hash = "r1" };

    private readonly RunnerFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private void Approve(IReadOnlyDictionary<string, string>? skills)
    {
        var current = _fx.Store.Load(RunnerFixture.Spec).Value;
        var state = new SpecState
        {
            SpecId = RunnerFixture.Spec,
            Status = SpecStatus.InProgress,
            Tasks = [new TaskState { TaskId = "T1", ApprovalHash = "h" }],
            SkillHashes = skills,
        };
        Assert.True(_fx.Store.Save(state, current.Hash).IsSuccess);
    }

    private Task<RunReport> Run(params TaskSkill[] skills) =>
        _fx.Runner(new RunnerOptions { FinalVerification = true }).RunAsync(RunnerFixture.Spec, [new RunTask(T1, "h", skills)], CancellationToken.None, Spec);

    [Fact]
    public async Task Run_BuilderAndReviewerSkills_EachSessionGetsOnlyItsRoles_RPL055()
    {
        Approve(new Dictionary<string, string> { ["api-build"] = "b1", ["api-review"] = "r1" });

        var report = await Run(Builder, Reviewer);

        Assert.Equal(RunEnd.Completed, report.End);
        var brief = ExecutorBrief.Build(Assert.Single(_fx.Executor.Calls).Request.Brief);
        Assert.Contains("## Skill: api-build", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("api-review", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("validates input", brief, StringComparison.Ordinal);

        var review = _fx.Reviewer.Calls.First(c => c.Task.Id == "T1");
        Assert.Equal(["api-review"], review.Skills.Select(s => s.Name));
        var final = _fx.Reviewer.Calls.Single(c => c.Task.Id == FinalVerification.ScratchId);
        Assert.Equal(["api-review"], final.Skills.Select(s => s.Name)); // the final check judges with the feature's reviewer skills
    }

    [Fact]
    public async Task Run_SkillChangedAfterApproval_ParksAsExternalEditBeforeAnySession_DLV005()
    {
        Approve(new Dictionary<string, string> { ["api-build"] = "b1", ["api-review"] = "r1" });

        var report = await Run(Builder, Reviewer with { Hash = "tampered" });

        Assert.Equal(RunEnd.NeedsYou, report.End);
        var task = _fx.TaskState("T1");
        Assert.Equal(NeedsYouKind.ExternalEdit, task.NeedsYou[^1].Kind);
        Assert.Contains("api-review", task.NeedsYou[^1].Detail, StringComparison.Ordinal);
        Assert.Empty(_fx.Executor.Calls);
    }

    [Fact]
    public async Task Run_ReviewerSkillChangedBeforeTheFinalCheck_LeftOutAndSaid_DLV005()
    {
        Approve(new Dictionary<string, string> { ["api-build"] = "b1", ["api-review"] = "r1" });
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId ? throw new InvalidOperationException("killed in the final check") : FakeReviewer.Approve(r);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Builder, Reviewer)); // T1 done, the final check not yet
        _fx.Reviewer.Default = null;

        var report = await Run(Builder, Reviewer with { Hash = "tampered" });

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Empty(_fx.Reviewer.Calls.Last(c => c.Task.Id == FinalVerification.ScratchId).Skills);
        Assert.Contains(report.Warnings, w => w.Code == DeliveryCodes.ExternalEdit && w.Detail.Contains("api-review", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_SpecApprovedBeforeSkillRoles_LegacySkillsStillReachTheBuilder()
    {
        Approve(null);

        var report = await Run(new TaskSkill("api-build", "Old skill text."));

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Contains("Old skill text.", ExecutorBrief.Build(Assert.Single(_fx.Executor.Calls).Request.Brief), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("b1", null, "removed")]
    [InlineData(null, "b1", "never approved")]
    [InlineData("b1", "b2", "changed")]
    public void SkillDrift_FileNotTheApprovedOne_SaysWhy_DLV005(string? approved, string? read, string expected)
    {
        var map = approved is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["api-build"] = approved };
        TaskSkill[] present = read is null ? [] : [Builder with { Hash = read }];

        Assert.Contains(expected, SkillPlan.Drift(map, ["api-build"], present), StringComparison.Ordinal);
        Assert.Null(SkillPlan.Drift(map, [], []));
        Assert.Null(SkillPlan.Drift(null, ["api-build"], present));
    }

    [Fact]
    public void ReviewFacts_ReviewerSkills_ShownAsGuidanceBuilderSkillsNever()
    {
        var input = new ReviewFactsInput(T1, [], "base", "head", [], RunnerFixture.Evidence("head", Core.Delivery.Proof.ProofStatus.Passed).Value,
            null, [], 1024) { Skills = [Builder, Reviewer] };

        var text = ReviewFactsBuilder.Build(input).Text;

        Assert.Contains("## Reviewer skill: api-review\n" + ReviewFactsBuilder.SkillsAreGuidance, text, StringComparison.Ordinal);
        Assert.DoesNotContain("api-build", text, StringComparison.Ordinal);
    }
}
