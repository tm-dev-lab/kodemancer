using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-24 review round 1: the rewrite bound to its approval (F-01), decisions taken alone kept through a kill or a Pause
/// (F-02), the one Pause read by the runner at its safe points (F-05), and the rewriting planner's spend (8).
/// </summary>
public sealed class AutonomousReviewFixTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private readonly RunnerFixture _fx = new();

    public AutonomousReviewFixTests() => _fx.Approve("T1");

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
    public async Task Run_AutonomousRewriteThenReviseAndReapprove_TheFileTextWinsInTheAttemptAndTheReceipt_F01()
    {
        var rewriter = new FakeRewriter(r => new TaskRewrite("Planner title", "Planner objective", [.. r.Task.Criteria, "Planner criterion"], r.Task.Scope, r.Task.Tier));
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        await Run(Autonomous(rewriter));
        Assert.Equal("h", _fx.TaskState("T1").Rewrite!.FromHash); // bound to the approval it was made from

        // The human revises the task file, approves it again (a new hash) and the delivery goes on.
        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "revise_task", null).IsSuccess);
        Assert.Null(_fx.TaskState("T1").Rewrite);
        SetApprovalHash("h2");
        var revised = T1 with { Title = "Human title", Objective = "Human objective", Criteria = ["It works", "Human criterion"] };
        _fx.Reviewer.Default = FakeReviewer.Approve;

        var report = await _fx.Runner(Autonomous(rewriter)).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(revised, "h2")], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Single(rewriter.Calls);
        Assert.Equal("Human objective", _fx.Executor.Calls[^1].Request.Brief.Task.Objective);
        var receipt = IntegratedReceipt("T1");
        Assert.Equal("Human title", receipt.Title);
        Assert.Equal(["It works", "Human criterion"], receipt.Criteria.Select(c => c.Text));
    }

    [Fact]
    public async Task Run_RewriteMadeFromAnotherApproval_NotApplied_F01()
    {
        // Bound to the hash alone: even a rewrite nobody cleared never overrides a file approved again.
        _fx.SetState(new TaskState
        {
            TaskId = "T1", ApprovalHash = "h",
            Rewrite = new TaskRewrite("Old title", "Old objective", ["It works", "Old"], ["**"], TaskTier.Complex) { FromHash = "h0" },
        });

        var report = await Run(Autonomous());

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(T1.Objective, _fx.Executor.Calls.Single().Request.Brief.Task.Objective);
        Assert.Equal(TaskTier.Normal, _fx.Executor.Calls.Single().Tier);
        Assert.Equal(T1.Title, IntegratedReceipt("T1").Title);
    }

    [Fact]
    public async Task Unblock_Retry_ClearsTheRewrite_F01()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        await Run(Autonomous(new FakeRewriter(r => new TaskRewrite(r.Task.Title, "again", r.Task.Criteria, r.Task.Scope, r.Task.Tier))));
        Assert.NotNull(_fx.TaskState("T1").Rewrite);

        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "retry", "try the original").IsSuccess);

        Assert.Null(_fx.TaskState("T1").Rewrite);
        Assert.Single(_fx.TaskState("T1").DecidedAlone); // the record of the rewrite stays
    }

    [Fact]
    public async Task Run_AutonomousPausedAfterADeniedCommand_TheDenialIsKeptAndInTheReceiptAfterResume_F02()
    {
        var denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now, ["git push origin main"]);
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.Cancelled, "cancelled") { Decisions = [denied] });

        var paused = await Run(Autonomous());

        Assert.Equal(RunEnd.Cancelled, paused.End);
        Assert.Equal(denied, Assert.Single(_fx.TaskState("T1").DecidedAlone));
        Assert.Equal(RunEnd.Completed, (await Run(Autonomous())).End);
        Assert.Equal(denied, Assert.Single(IntegratedReceipt("T1").DecidedAlone));
    }

    [Fact]
    public async Task Run_AutonomousDenialInTheSession_SavedAtOnceSoAKillKeepsIt_F02()
    {
        var denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now, ["npm publish"]);
        _fx.Executor.Script.Enqueue(r =>
        {
            r.DecisionTaken!(denied);
            Assert.Equal(denied, Assert.Single(_fx.TaskState("T1").DecidedAlone)); // on disk before the session ends
            throw new InvalidOperationException("killed");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(Autonomous()));

        Assert.Equal(denied, Assert.Single(_fx.TaskState("T1").DecidedAlone));
        Assert.Equal(RunEnd.Completed, (await Run(Autonomous())).End);
        Assert.Equal(denied, Assert.Single(IntegratedReceipt("T1").DecidedAlone)); // counted once
    }

    [Fact]
    public async Task Run_AutonomousSessionEndsWithDecisionsAlreadySaved_NotCountedTwice_F02()
    {
        var denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now, ["npm publish"]);
        _fx.Executor.Script.Enqueue(r =>
        {
            r.DecisionTaken!(denied);
            return _fx.Executor.Work(r) with { Decisions = [denied] };
        });

        Assert.Equal(RunEnd.Completed, (await Run(Autonomous())).End);
        Assert.Equal(denied, Assert.Single(IntegratedReceipt("T1").DecidedAlone));
    }

    [Fact]
    public async Task Run_GuidedSession_NoDecisionCallback()
    {
        await Run(new RunnerOptions());

        Assert.Null(_fx.Executor.Calls.Single().Request.DecisionTaken);
    }

    [Theory]
    [InlineData(AutonomyMode.Autonomous)]
    [InlineData(AutonomyMode.Guided)]
    public async Task Run_PausedBetweenAttempts_StopsWithProjectPausedThenResumes_F05(AutonomyMode mode)
    {
        var paused = false;
        _fx.Reviewer.Script.Enqueue(r =>
        {
            paused = true; // the user pauses while the first attempt is reviewed
            return _fx.Reviewer.Reject(r);
        });
        var options = new RunnerOptions { Mode = mode, Clock = () => Now, Paused = () => paused };

        var report = await Run(options);

        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Paused), (report.End, report.Code));
        Assert.Single(_fx.Executor.Calls); // the next attempt did not start
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, _fx.TaskState("T1").Status);
        Assert.Null(report.Parked); // a pause is not a park: the feature keeps its place
        Assert.Null(_fx.State().Parked);

        paused = false;
        Assert.Equal(RunEnd.Completed, (await Run(options)).End);
        Assert.Equal(2, _fx.Executor.Calls.Count);
    }

    [Theory]
    [InlineData(AutonomyMode.Autonomous, true)]
    [InlineData(AutonomyMode.Guided, false)]
    public async Task Run_ConsentWithdrawnBetweenAttempts_AutonomousStopsAtTheSafePoint_ReviewF03(AutonomyMode mode, bool stops)
    {
        var withdrawn = false;
        _fx.Reviewer.Script.Enqueue(r =>
        {
            withdrawn = true; // the user switches back to Guided while the first attempt is reviewed
            return _fx.Reviewer.Reject(r);
        });
        var options = new RunnerOptions { Mode = mode, Clock = () => Now, AutonomyWithdrawn = () => withdrawn };

        var report = await Run(options);

        if (!stops)
        {
            Assert.Equal(RunEnd.Completed, report.End); // only an Autonomous run reads it
            return;
        }
        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Withdrawn), (report.End, report.Code));
        Assert.Single(_fx.Executor.Calls); // the next attempt did not start
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, _fx.TaskState("T1").Status); // work kept
        Assert.Null(report.Parked); // a stop, not a park
        Assert.Null(_fx.State().Parked);
        Assert.Equal(RunEnd.Completed, (await Run(options with { Mode = AutonomyMode.Guided })).End); // the next run, Guided
    }

    [Fact]
    public async Task Run_PausedBeforeTheFirstTask_NothingStarts_F05()
    {
        var report = await Run(new RunnerOptions { Paused = () => true });

        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Paused), (report.End, report.Code));
        Assert.Empty(_fx.Executor.Calls);
        Assert.Equal(DeliveryTaskStatus.Todo, _fx.TaskState("T1").Status);
    }

    [Fact]
    public async Task Run_AutonomousRewrite_PlannerSpendCountsForThe80PercentWarning()
    {
        var events = new RecordedEvents();
        var rewriter = new FakeRewriter(r =>
        {
            Assert.Empty(events.All.OfType<SpendLimitWarning>());
            var spend = new SpendEntry(Now, RunnerFixture.Spec, "T1", "planner", "", "m", 1, 1, 0.9m);
            Assert.True(SpendLog.Append(_fx.SpendFile, spend).IsSuccess); // as ModelTaskRewriter does
            r.SpendAppended!(spend);
            return new TaskRewrite(r.Task.Title, "again", r.Task.Criteria, r.Task.Scope, r.Task.Tier);
        });
        for (var i = 0; i < 3; i++)
            _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        await Run(Autonomous(rewriter) with { SpecBudget = new RunBudget(MaxUsd: 1m), Events = events });

        Assert.Contains(events.All.OfType<SpendAppended>(), e => e.Role == "planner");
        Assert.Single(events.All.OfType<SpendLimitWarning>());
    }

    private void SetApprovalHash(string hash)
    {
        var snapshot = _fx.Store.Load(RunnerFixture.Spec).Value;
        var s = snapshot.State!;
        Assert.True(_fx.Store.Save(s with { Tasks = s.Tasks.Select(t => t with { ApprovalHash = hash }).ToList() }, snapshot.Hash).IsSuccess);
    }

    [Fact]
    public async Task Run_PausedWhileAFailingProofRuns_TheNextSessionOfTheAttemptDoesNotStart_F05()
    {
        var paused = false;
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);
        _fx.ProofFake.During = _ => paused = true; // the user pauses while the proof runs
        var options = Autonomous() with { Paused = () => paused };

        var report = await Run(options);

        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Paused), (report.End, report.Code));
        Assert.Single(_fx.Executor.Calls); // the test-cycle retry waits for the resume
        Assert.Equal(DeliveryTaskStatus.InProgress, _fx.TaskState("T1").Status);

        paused = false;
        _fx.ProofFake.During = null;
        Assert.Equal(RunEnd.Completed, (await Run(options)).End);
        Assert.Single(_fx.TaskState("T1").AttemptLog); // the same attempt went on
    }
}
