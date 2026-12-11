using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>Resume paths: parked tasks continued, kills inside integration and after a rejection, the human's retry.</summary>
public sealed class DeliveryRunnerResumeTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    public DeliveryRunnerResumeTests() => _fx.Approve("T1");

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    public void Dispose() => _fx.Dispose();

    private Task<RunReport> Run(RunnerOptions? options = null, string hash = "h", Action<string>? integrationCrash = null) =>
        _fx.Runner(options, integrationCrash).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1, hash)], CancellationToken.None);

    private static Action<string> CrashOnceAt(string point)
    {
        var crashed = false;
        return p =>
        {
            if (p == point && !crashed)
            {
                crashed = true;
                throw new InvalidOperationException("killed at " + p);
            }
        };
    }

    [Fact]
    public async Task Run_BudgetParkThenContinue_StartsTheAttempt()
    {
        Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T0", "executor", "", "m", 1, 1, 1m)).IsSuccess);
        Assert.Equal(RunnerCodes.SpecBudget, (await Run(new RunnerOptions { SpecBudget = new RunBudget(MaxUsd: 1m) })).Code);

        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", null).IsSuccess);
        Assert.Equal(DeliveryTaskStatus.Todo, _fx.TaskState("T1").Status);
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Single(_fx.TaskState("T1").AttemptLog);
    }

    [Fact]
    public async Task Run_TaskFileEditedWhileWaiting_KeepsTheWait()
    {
        // M3-37: was Supervised's acceptance wait; a question waits the same way.
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.NeedsYou, "question") { NeedsYou = NeedsYouKind.Question, Detail = "A or B?" });
        Assert.Equal(RunEnd.NeedsYou, (await Run()).End);
        var waiting = _fx.TaskState("T1");
        _fx.SetState(waiting with { ApprovalHash = "aaaa" });

        var report = await Run(null, "bbbb");

        Assert.Equal(RunEnd.NeedsYou, report.End);
        var t = _fx.TaskState("T1");
        Assert.Equal((waiting.ResumeStatus, DeliveryTaskStatus.NeedsYou), (t.ResumeStatus, t.Status));
        Assert.Single(t.NeedsYou);
    }

    [Fact]
    public async Task Run_ProofLeavesAFileBehind_BlocksWorktreeDirty()
    {
        _fx.ProofFake.During = worktree => File.WriteAllText(Path.Combine(worktree, "junk.txt"), "x");

        var report = await Run();

        // DLV-022: the tested tree is not the committed one.
        Assert.Equal(RunnerCodes.WorktreeDirty, report.Code);
        Assert.Empty(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Unblock_RetryThenSameFailure_BlocksAtTheFirstRepeat()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);
        var manual = new RunnerOptions { AutoRetry = false }; // M3-36: the M2 block itself
        await Run(manual);
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);

        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "retry", null).IsSuccess);
        var report = await Run(manual);

        // DLV-036: the signature survives the human's choice, so one repeat returns to the human.
        Assert.Equal(ProofCodes.TestsFailed, report.Code);
        Assert.Equal(3, _fx.Executor.Calls.Count);
    }

    [Fact]
    public async Task Run_KilledAfterPersistedRejection_NextAttemptRuns()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        var options = new RunnerOptions { CrashPoint = CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, _fx.TaskState("T1").Status);

        var report = await Run(options);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(1, _fx.TaskState("T1").Attempts);
        Assert.Equal(2, _fx.TaskState("T1").AttemptLog.Count);
    }

    [Fact]
    public async Task Run_WeakenedChecksKilledAfterTheReview_RejectedAndRedoneInGuided()
    {
        _fx.Reviewer.Script.Enqueue(FakeReviewer.ApproveWeakened);
        var options = new RunnerOptions { CrashPoint = CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));

        // M3-36: the rejection and its finding were one write; nothing weakened is integrated and no one is asked.
        var t = _fx.TaskState("T1");
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, t.Status);
        Assert.Equal("WC-1", Assert.Single(t.Findings, f => f.Status == FindingStatus.Open).Id);
        Assert.Empty(t.NeedsYou);
        Assert.Empty(t.DecidedAlone); // Guided: the finding is the record, no "decided alone" chip
        Assert.Null(_fx.IntegrationCommit("T1"));

        var report = await Run(options);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(2, _fx.Executor.Calls.Count);
        Assert.Equal("WC-1", Assert.Single(_fx.Executor.Calls[1].Request.Brief.OpenFindings).Id);
        Assert.NotEqual(_fx.Reviewer.Calls[0].Evidence.TestedSha, _fx.TaskState("T1").ReviewedSha);
    }

    [Fact]
    public async Task Run_SpecCapOnlyAndSessionOverspends_ParksSpecBudgetWithoutAnAttempt()
    {
        var cap = new RunBudget(MaxUsd: 1m);
        _fx.Executor.Script.Enqueue(r =>
        {
            Assert.Equal(cap, r.SpecBudget); // the session is capped by the spec remainder too
            Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T1", "executor", "", "m", 1, 1, 0.9m)).IsSuccess);
            return new Core.Delivery.Executor.ExecutorOutcome(Core.Delivery.Executor.ExecutorEnd.BudgetExceeded, "budget");
        });

        var report = await Run(new RunnerOptions { SpecBudget = cap });

        Assert.Equal((RunEnd.NeedsYou, RunnerCodes.SpecBudget), (report.End, report.Code));
        Assert.Equal(0, _fx.TaskState("T1").Attempts);
        Assert.Empty(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Run_GreenProofAfterRetry_DisarmsTheSignature()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);

        await Run();

        // DLV-036: green disarms.
        Assert.Null(_fx.TaskState("T1").LastFailure);
    }

    [Fact]
    public async Task Run_ReviewerGetsTheSmallerRemainingCap()
    {
        Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T0", "executor", "", "m", 0, 0, 0.75m)).IsSuccess);

        await Run(new RunnerOptions { TaskBudget = new RunBudget(MaxUsd: 5m), SpecBudget = new RunBudget(MaxUsd: 1m) });

        Assert.Equal(0.25m, _fx.Reviewer.Calls[0].Budget!.MaxUsd);
    }

    public static TheoryData<string> IntegrationPoints => [.. IntegrationCrashPoints.All];

    [Theory]
    [MemberData(nameof(IntegrationPoints))]
    public async Task Run_KilledInsideIntegration_NextRunFinishesWithOneReview(string point)
    {
        var crash = CrashOnceAt(point);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(integrationCrash: crash));

        var report = await Run(integrationCrash: crash);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T1").Status);
        Assert.Single(_fx.Reviewer.Calls);
    }
}
