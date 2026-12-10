using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-24: what Autonomous mode decides alone inside a run (BLUEPRINT §4.1, the Autonomous paragraph); Guided stays as it was.</summary>
public sealed class AutonomousRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly RunnerFixture _fx = new();

    public AutonomousRunTests() => _fx.Approve("T1");

    /// <summary>The fixture's executor writes <c>T1.txt</c> at the root; this task's scope is <c>src/**</c> only.</summary>
    private static readonly TaskDocument Narrow = RunnerFixture.Doc("T1") with { Scope = ["src/**"] };

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly decimal[] Spends = [0.5m, 0.35m, 0.1m];

    public void Dispose() => _fx.Dispose();

    private static RunnerOptions Autonomous(ITaskRewriter? rewriter = null) =>
        new() { Mode = AutonomyMode.Autonomous, Rewriter = rewriter, Clock = () => Now };

    private Task<RunReport> Run(RunnerOptions options, TaskDocument? doc = null) =>
        _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(doc ?? T1)], CancellationToken.None);

    private Receipt IntegratedReceipt(string taskId)
    {
        var commit = _fx.IntegrationCommit(taskId)!;
        var bytes = GitTreeReader.ReadFile(_fx.Main, commit, $".kodemancer/specs/{RunnerFixture.Spec}/receipts/{taskId}.json").Value!;
        return Receipt.FromJson(bytes).Value;
    }

    [Fact]
    public async Task Run_AutonomousChangeOutsideScopeApproved_AcceptedAndListedInStateAndReceipt()
    {
        var report = await Run(Autonomous(), Narrow);

        Assert.Equal(RunEnd.Completed, report.End);
        // (2) the reviewer is told, as app facts, which files are outside the scope; approving accepts them.
        Assert.Contains("outside the task's scope", _fx.Reviewer.Calls.Single().ExecutorClaims, StringComparison.Ordinal);
        Assert.Contains("- T1.txt", _fx.Reviewer.Calls.Single().ExecutorClaims, StringComparison.Ordinal);
        var decision = Assert.Single(_fx.TaskState("T1").DecidedAlone);
        Assert.Equal((DecisionKind.ScopeAccepted, AutonomyCodes.ReviewerApproved, Now), (decision.Kind, decision.Reason, decision.At));
        Assert.Equal(["T1.txt"], decision.Details);
        Assert.Equal(decision, Assert.Single(IntegratedReceipt("T1").DecidedAlone));
        Assert.True(_fx.Executor.Calls.Single().Request.Autonomous);
    }

    [Fact]
    public async Task Run_GuidedChangeOutsideScope_NothingDecidedAlone()
    {
        var report = await Run(new RunnerOptions(), Narrow);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.DoesNotContain("outside the task's scope", _fx.Reviewer.Calls.Single().ExecutorClaims ?? "", StringComparison.Ordinal);
        Assert.Empty(_fx.TaskState("T1").DecidedAlone);
        Assert.Empty(IntegratedReceipt("T1").DecidedAlone);
        Assert.False(_fx.Executor.Calls.Single().Request.Autonomous);
    }

    [Fact]
    public async Task Run_AutonomousWeakenedChecks_RejectedAutomaticallyAndRedoneNeverIntegratedWeakened()
    {
        _fx.Reviewer.Script.Enqueue(FakeReviewer.ApproveWeakened);

        var report = await Run(Autonomous());

        // (5) no Needs-you stop: a rejection with a finding the next review must close; only the redone work integrates.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(2, _fx.Executor.Calls.Count);
        Assert.Equal("WC-1", Assert.Single(_fx.Executor.Calls[1].Request.Brief.OpenFindings).Id);
        var t = _fx.TaskState("T1");
        Assert.Equal(1, t.Attempts);
        Assert.Empty(t.NeedsYou);
        Assert.Equal(FindingStatus.Resolved, t.Findings.Single(f => f.Id == "WC-1").Status);
        var decision = Assert.Single(t.DecidedAlone);
        Assert.Equal((DecisionKind.WeakenedChecksRejected, AutonomyCodes.WeakenedChecks), (decision.Kind, decision.Reason));
        Assert.Equal(t.ReviewedSha, IntegratedReceipt("T1").Review.ReviewedSha);
        Assert.NotEqual(_fx.Reviewer.Calls[0].Evidence.TestedSha, t.ReviewedSha);
    }

    [Fact]
    public async Task Run_AutonomousWeakenedChecksKilledAfterTheReview_RejectionAndRecordWereOneWrite()
    {
        _fx.Reviewer.Script.Enqueue(FakeReviewer.ApproveWeakened);
        var crashed = false;
        var options = Autonomous() with
        {
            CrashPoint = p =>
            {
                if (p == RunnerCrashPoints.AfterReviewPersisted && !crashed)
                {
                    crashed = true;
                    throw new InvalidOperationException("killed");
                }
            },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));

        var t = _fx.TaskState("T1");
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, t.Status);
        Assert.Equal(DecisionKind.WeakenedChecksRejected, Assert.Single(t.DecidedAlone).Kind);
        Assert.Null(_fx.IntegrationCommit("T1"));
        Assert.Equal(RunEnd.Completed, (await Run(options)).End);
    }

    [Fact]
    public async Task Run_AutonomousThirdRejection_RewrittenOnceWithTheFindingsThenOneMoreAttempt()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite("Task T1, smaller", "Do T1 step by step", [.. r.Task.Criteria, "Edge case covered"], r.Task.Scope, TaskTier.Complex));
        for (var i = 0; i < 3; i++)
            _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        var report = await Run(Autonomous(rewriter));

        // (3) three rejections, one rewrite (with the findings and the block), one more attempt that passes.
        Assert.Equal(RunEnd.Completed, report.End);
        var asked = Assert.Single(rewriter.Calls);
        Assert.Equal(RunnerCodes.Rejections, asked.Block.Code);
        Assert.Equal(3, asked.Findings.Count(f => f.Status == FindingStatus.Open));
        Assert.Equal(4, _fx.Executor.Calls.Count);
        var last = _fx.Executor.Calls[^1];
        Assert.Equal("Do T1 step by step", last.Request.Brief.Task.Objective);
        Assert.Equal(TaskTier.Complex, last.Tier);
        var t = _fx.TaskState("T1");
        Assert.NotNull(t.Rewrite);
        var decision = Assert.Single(t.DecidedAlone);
        Assert.Equal((DecisionKind.TaskRewritten, RunnerCodes.Rejections), (decision.Kind, decision.Reason));
        Assert.Contains("added criterion: Edge case covered", decision.Details);
        var receipt = IntegratedReceipt("T1");
        Assert.Equal(["It works", "Edge case covered"], receipt.Criteria.Select(c => c.Text));
        Assert.Equal(decision, Assert.Single(receipt.DecidedAlone));
    }

    [Fact]
    public async Task Run_AutonomousStillFailingAfterTheRewrite_ParksTheFeatureWithoutHoldingTheSlot()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite(r.Task.Title, "again", r.Task.Criteria, r.Task.Scope, r.Task.Tier));
        _fx.Reviewer.Default = _fx.Reviewer.Reject;

        var report = await Run(Autonomous(rewriter));

        // (7) one rewrite only: the next rejection blocks again and the feature is parked; the queue may go on.
        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Equal(RunnerCodes.Rejections, report.Code);
        Assert.Single(rewriter.Calls);
        Assert.Equal(4, _fx.Executor.Calls.Count);
        Assert.Equal(new FeaturePark(RunnerCodes.Rejections, "T1", Now), report.Parked);
        var spec = _fx.State();
        Assert.Equal(report.Parked, spec.Parked);
        Assert.True(ProjectGate.IsActive(spec));
        Assert.False(ProjectGate.HoldsSlot(spec));
        Assert.Null(ProjectGate.FindActive(_fx.Paths).Value);
    }

    [Fact]
    public async Task Run_AutonomousRewriteDropsACriterion_RefusedAndParked()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite(r.Task.Title, "easier", ["Something else"], r.Task.Scope, r.Task.Tier));
        _fx.Reviewer.Default = _fx.Reviewer.Reject;

        var report = await Run(Autonomous(rewriter));

        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Contains(report.Warnings, w => w.Code == AutonomyCodes.RewriteInvalid);
        Assert.Equal(3, _fx.Executor.Calls.Count);
        Assert.Null(_fx.TaskState("T1").Rewrite);
        Assert.NotNull(report.Parked);
    }

    [Fact]
    public async Task Run_AutonomousEnvironmentalBlock_NotRewrittenButParked()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite(r.Task.Title, "x", r.Task.Criteria, r.Task.Scope, r.Task.Tier));
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.Failed, "tier_unbound") { Detail = "no model" });

        var report = await Run(Autonomous(rewriter));

        Assert.Equal((RunEnd.Blocked, "tier_unbound"), (report.End, report.Code));
        Assert.Empty(rewriter.Calls);
        Assert.Equal("tier_unbound", _fx.State().Parked!.Code);
    }

    [Fact]
    public async Task Run_GuidedThirdRejection_NeverRewrittenNorParked()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite(r.Task.Title, "x", r.Task.Criteria, r.Task.Scope, r.Task.Tier));
        _fx.Reviewer.Default = _fx.Reviewer.Reject;

        var report = await Run(new RunnerOptions { Rewriter = rewriter });

        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Empty(rewriter.Calls);
        Assert.Null(report.Parked);
        Assert.Null(_fx.State().Parked);
        Assert.True(ProjectGate.HoldsSlot(_fx.State()));
    }

    [Fact]
    public async Task Run_AutonomousQuestionWithOptions_MostCarefulOptionTakenAndTheSameAttemptGoesOn()
    {
        _fx.Executor.Script.Enqueue(_ => Asked(new ExecutorQuestion("Hide the button for read-only users?", ["hide it", "show it disabled"]), null));

        var report = await Run(Autonomous());

        // (4) the first option is the most careful by the executor's contract; no Needs-you stop, no new attempt.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Contains("the most careful option: hide it", _fx.Executor.Calls[1].Request.Brief.Note, StringComparison.Ordinal);
        var t = _fx.TaskState("T1");
        Assert.Single(t.AttemptLog);
        Assert.Empty(t.NeedsYou);
        var decision = Assert.Single(t.DecidedAlone);
        Assert.Equal((DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption), (decision.Kind, decision.Reason));
        Assert.Equal(["Hide the button for read-only users?", "chosen: hide it", "not taken: show it disabled"], decision.Details);
    }

    [Fact]
    public async Task Run_AutonomousQuestionWithoutOptions_RecordedAndToldNoOneAnswers()
    {
        _fx.Executor.Script.Enqueue(_ => Asked(new ExecutorQuestion("Which colour?", []), null));

        var report = await Run(Autonomous());

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.StartsWith(CarefulAnswer.NoOneAnswers, _fx.Executor.Calls[1].Request.Brief.Note, StringComparison.Ordinal);
        Assert.Equal(AutonomyCodes.NoOptions, Assert.Single(_fx.TaskState("T1").DecidedAlone).Reason);
    }

    [Fact]
    public async Task Run_AutonomousNeedsScope_ToldToGoOnTheReviewerJudges()
    {
        _fx.Executor.Script.Enqueue(_ => Asked(null, new ScopeRequest(["docs/a.md"], "the guide must change")));

        var report = await Run(Autonomous(), Narrow);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Contains("docs/a.md", _fx.Executor.Calls[1].Request.Brief.Note, StringComparison.Ordinal);
        Assert.Equal([DecisionKind.ScopeRequested, DecisionKind.ScopeAccepted], _fx.TaskState("T1").DecidedAlone.Select(d => d.Kind));
    }

    [Fact]
    public async Task Run_AutonomousAgentKeepsAsking_BoundedLikeInterruptionsThenBlocked()
    {
        for (var i = 0; i < 3; i++)
            _fx.Executor.Script.Enqueue(_ => Asked(new ExecutorQuestion("Again?", ["no", "yes"]), null));

        var report = await Run(Autonomous());

        // RPL-022's bound: an agent that only asks never loops until the cap.
        Assert.Equal((RunEnd.Blocked, RunnerCodes.Interrupted), (report.End, report.Code));
        Assert.Equal(3, _fx.Executor.Calls.Count);
        Assert.Equal(2, _fx.TaskState("T1").DecidedAlone.Count);
        Assert.NotNull(report.Parked);
    }

    [Fact]
    public async Task Run_AutonomousSessionDeniedCommands_RecordedInTheTask()
    {
        var denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now, ["git push origin main"]);
        _fx.Executor.Script.Enqueue(r => _fx.Executor.Work(r) with { Decisions = [denied] });

        var report = await Run(Autonomous());

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(denied, Assert.Single(_fx.TaskState("T1").DecidedAlone));
        Assert.Equal(denied, Assert.Single(IntegratedReceipt("T1").DecidedAlone));
    }

    [Fact]
    public async Task Run_AutonomousSpecBudgetReached_FeatureParkedInNeedsYou()
    {
        Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(Now, RunnerFixture.Spec, "T0", "executor", "", "m", 50, 50, 1m)).IsSuccess);

        var report = await Run(Autonomous() with { SpecBudget = new RunBudget(MaxUsd: 1m) });

        // (6) only this feature stops: it waits in Needs you without holding the slot.
        Assert.Equal((RunEnd.NeedsYou, RunnerCodes.SpecBudget), (report.End, report.Code));
        Assert.Equal(NeedsYouKind.Budget, _fx.TaskState("T1").NeedsYou.Single().Kind);
        Assert.Equal(RunnerCodes.SpecBudget, report.Parked!.Code);
        Assert.False(ProjectGate.HoldsSlot(_fx.State()));
    }

    [Fact]
    public async Task Run_ParkedFeatureRunsAgain_TheMarkIsCleared()
    {
        Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(Now, RunnerFixture.Spec, "T0", "executor", "", "m", 50, 50, 1m)).IsSuccess);
        await Run(Autonomous() with { SpecBudget = new RunBudget(MaxUsd: 1m) });
        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", null).IsSuccess);

        var report = await Run(Autonomous() with { SpecBudget = new RunBudget(MaxUsd: 5m) });

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Null(report.Parked);
        Assert.Null(_fx.State().Parked);
    }

    [Theory]
    [InlineData(AutonomyMode.Autonomous, 1)]
    [InlineData(AutonomyMode.Guided, 0)]
    public async Task Run_SpendCrosses80Percent_OneCodedWarningInAutonomousOnly(AutonomyMode mode, int expected)
    {
        var events = new RecordedEvents();
        _fx.Executor.Script.Enqueue(r =>
        {
            foreach (var usd in Spends)
            {
                var entry = new SpendEntry(Now, RunnerFixture.Spec, "T1", "executor", "", "m", 1, 1, usd);
                Assert.True(SpendLog.Append(_fx.SpendFile, entry).IsSuccess);
                r.SpendAppended!(entry);
            }
            return _fx.Executor.Work(r);
        });

        await Run(new RunnerOptions { Mode = mode, SpecBudget = new RunBudget(MaxUsd: 1m), Events = events });

        // (8) 50% says nothing, 85% warns once, 95% does not repeat it; the run itself goes on below the limit.
        var warnings = events.All.OfType<SpendLimitWarning>().ToList();
        Assert.Equal(expected, warnings.Count);
        Assert.All(warnings, w => Assert.Equal((RunnerFixture.Spec, "T1", 0.85m, 1m), (w.SpecId, w.TaskId, w.SpentUsd, w.LimitUsd)));
        Assert.Equal(3, events.All.OfType<SpendAppended>().Count(e => e.Role == "executor"));
    }

    private static ExecutorOutcome Asked(ExecutorQuestion? question, ScopeRequest? scope) =>
        new(ExecutorEnd.NeedsYou, question is null ? "needs_scope" : "question")
        {
            NeedsYou = question is null ? NeedsYouKind.NeedsScope : NeedsYouKind.Question,
            Result = RunnerFixture.Result() with { Question = question, NeedsScope = scope },
        };

}

/// <summary>A rewriter that answers from the request and records every call.</summary>
internal sealed class FakeRewriter(Func<RewriteRequest, TaskRewrite> rewrite) : ITaskRewriter
{
    public List<RewriteRequest> Calls { get; } = [];

    public Task<Result<TaskRewrite, DeliveryError>> RewriteAsync(RewriteRequest request, CancellationToken ct)
    {
        Calls.Add(request);
        return Task.FromResult(Result.Ok<TaskRewrite, DeliveryError>(rewrite(request)));
    }
}

/// <summary>Records every live event of a run.</summary>
internal sealed class RecordedEvents : IDeliveryEvents
{
    public List<DeliveryEvent> All { get; } = [];

    public void Publish(DeliveryEvent e) => All.Add(e);
}
