using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

public sealed class DeliveryRunnerTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    public DeliveryRunnerTests() => _fx.Approve("T1", "T2");

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly TaskDocument T2 = RunnerFixture.Doc("T2", TaskTier.Normal, "T1");

    private static RunTask[] Both => [RunnerFixture.Task(T2), RunnerFixture.Task(T1)];

    public void Dispose() => _fx.Dispose();

    /// <summary>M3-36: Guided without the one automatic retry, for the tests of the M2 block itself.</summary>
    private static readonly RunnerOptions Manual = new() { AutoRetry = false };

    private Task<RunReport> Run(RunnerOptions? options = null, params RunTask[] tasks) =>
        _fx.Runner(options).RunAsync(RunnerFixture.Spec, tasks.Length == 0 ? Both : tasks, CancellationToken.None);

    [Fact]
    public async Task Run_Completed_SavesHandoffOnceAsInformationalWarning()
    {
        var report = await Run();

        // M2-19: no base branch recorded in this fixture state, so the outcome is base_unknown; the run stays Completed.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(HandoffCodes.BaseUnknown, report.Handoff?.Code);
        Assert.Contains(report.Warnings, w => w.Code == HandoffCodes.BaseUnknown);
        var saved = _fx.State().Handoff;
        Assert.Equal(HandoffCodes.BaseUnknown, saved?.Code);

        var again = await Run();
        Assert.Equal(RunEnd.Completed, again.End);
        // Same integration tip: the saved outcome is reused, not decided again.
        Assert.NotNull(saved?.Tip);
        Assert.Equal(saved, _fx.State().Handoff);
    }

    [Fact]
    public async Task Run_CompletesTwice_HandsOffEachIntegrationTip_F03()
    {
        // The user's base: a branch checked out nowhere, at the commit the integration branch started from.
        var start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, "refs/heads/trunk", GitRefs.Absent, start, "test", WorktreeFixture.Identity).IsSuccess);
        _fx.Approve("T1");
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = start }, loaded.Hash).IsSuccess);

        var first = await Run(null, RunnerFixture.Task(T1));
        Assert.Equal(RunEnd.Completed, first.End);
        var tip1 = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.Equal(HandoffCodes.Delivered, first.Handoff?.Code);
        Assert.Equal(tip1, _fx.State().Handoff?.Tip);
        Assert.Equal(tip1, GitRefs.Tip(_fx.Main, "refs/heads/trunk").Value);

        // More work integrated after COMPLETED (here a task added by a new approval): the saved outcome is not reused.
        loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { Tasks = [.. loaded.State!.Tasks, new TaskState { TaskId = "T2", ApprovalHash = "h" }] }, loaded.Hash).IsSuccess);
        var second = await Run();
        Assert.Equal(RunEnd.Completed, second.End);
        var tip2 = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.NotEqual(tip1, tip2);
        // trunk sat at tip1 (moved only by the first hand-off, along the integration branch): fast-forwarded again.
        Assert.Equal(HandoffCodes.Delivered, second.Handoff?.Code);
        Assert.Equal(tip2, _fx.State().Handoff?.Tip);
        Assert.Equal(tip2, GitRefs.Tip(_fx.Main, "refs/heads/trunk").Value);
        // F-01 evidence: a real integration commits the spec folder's receipts, never .kodemancer/.gitignore, state or logs.
        var tree = GitTreeReader.Files(_fx.Main, tip2).Value;
        Assert.DoesNotContain(tree, p => p.StartsWith(".kodemancer/", StringComparison.Ordinal) && !p.StartsWith(".kodemancer/specs/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_TwoTasksWithDependency_IntegratesBothInOrder()
    {
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(["T1", "T2"], _fx.Executor.Calls.Select(c => c.Request.Brief.Task.Id));
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.NotNull(_fx.IntegrationCommit("T2"));
        Assert.All(_fx.State().Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.False(_fx.WorktreeExists("T1"));
        var t1 = _fx.TaskState("T1");
        Assert.Equal(TaskTier.Normal, Assert.Single(t1.AttemptLog).Tier);
        Assert.Equal("model-normal", t1.AttemptLog[0].Model);
        Assert.Equal("reviewer-model", t1.ReviewerModel);
        Assert.NotNull(t1.BaseSha);
        Assert.Contains("\"role\":\"reviewer\"", File.ReadAllText(_fx.SpendFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ProofFailsOnce_TestCycleInsideTheAttempt()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(2, _fx.Executor.Calls.Count);
        Assert.Equal("boom", _fx.Executor.Calls[1].Request.Brief.LastFailureTail);
        var t = _fx.TaskState("T1");
        Assert.Equal(0, t.Attempts); // DLV-070: cycles are not attempts
        Assert.Single(t.AttemptLog);
        Assert.Single(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Run_SameFailureTwice_BlocksAndStopsAtFirstBlocked()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed);

        var report = await Run(Manual);

        // DLV-035 then DLV-013: T2 never starts.
        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Equal(ProofCodes.TestsFailed, report.Code);
        Assert.Equal("T1", report.TaskId);
        Assert.All(_fx.Executor.Calls, c => Assert.Equal("T1", c.Request.Brief.Task.Id));
        var t = _fx.TaskState("T1");
        Assert.Equal(DeliveryTaskStatus.Blocked, t.Status);
        Assert.Equal(BlockClass.Quality, t.Block!.Class);
        Assert.Equal(["retry", "retry_higher_tier", "revise_task"], t.Block.Options.Select(o => o.Id));
        Assert.NotNull(t.LastFailure);
        Assert.Equal(SpecStatus.Blocked, _fx.State().Status);
        Assert.Empty(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Run_Rejection_NextAttemptSameTierWithFindings()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, report.End);
        var t = _fx.TaskState("T1");
        Assert.Equal(1, t.Attempts);
        Assert.Equal([TaskTier.Normal, TaskTier.Normal], t.AttemptLog.Select(a => a.Tier)); // DLV-071, O2 (b)
        Assert.Equal([TaskTier.Normal, TaskTier.Normal], _fx.Executor.Calls.Select(c => c.Tier));
        Assert.Equal("F-1", Assert.Single(_fx.Executor.Calls[1].Request.Brief.OpenFindings).Id);
        Assert.Equal(FindingStatus.Resolved, Assert.Single(t.Findings).Status);
        Assert.Empty(t.RejectedShas);
    }

    [Fact]
    public async Task Run_SecondRejection_NextAttemptOneTierUp()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal([TaskTier.Normal, TaskTier.Normal, TaskTier.Complex], _fx.TaskState("T1").AttemptLog.Select(a => a.Tier)); // O2 (b)
    }

    [Fact]
    public async Task Unblock_Retry_AfterEscalatedAttempts_RunsAtThePlannedTier()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        Assert.Equal(RunnerCodes.Rejections, (await Run(Manual, RunnerFixture.Task(T1))).Code);
        Assert.Equal(TaskTier.Complex, _fx.Executor.Calls[^1].Tier);

        var applied = _fx.Runner().Unblock(RunnerFixture.Spec, T1, "retry", null);

        Assert.True(applied.IsSuccess, applied.ToString());
        Assert.Null(applied.Value.TierFloor);
        Assert.Equal(RunEnd.Completed, (await Run(null, RunnerFixture.Task(T1))).End);
        Assert.Equal(TaskTier.Normal, _fx.Executor.Calls[^1].Tier); // O2: the human's resume resets the tier
    }

    [Fact]
    public async Task Run_ThirdRejection_BlocksWithAttemptsAtMax()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;

        var report = await Run(Manual, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Equal(RunnerCodes.Rejections, report.Code);
        var t = _fx.TaskState("T1");
        Assert.Equal(3, t.Attempts); // DLV-070: never above max
        Assert.Equal(3, _fx.Executor.Calls.Count);
        Assert.Equal(3, t.Findings.Count(f => f.Status == FindingStatus.Open));
        Assert.Null(_fx.IntegrationCommit("T1"));
    }

    [Fact]
    public async Task Run_RejectedAgainOnSameHead_BlocksStalled()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        _fx.Executor.Script.Enqueue(_fx.Executor.Work);
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.Submitted, "submitted") { Result = RunnerFixture.Result() });

        var report = await Run(Manual, RunnerFixture.Task(T1));

        // DLV-057: nothing new since the last rejection.
        Assert.Equal(RunnerCodes.StalledReview, report.Code);
        Assert.Equal(1, _fx.TaskState("T1").Attempts);
        Assert.Equal(2, _fx.Reviewer.Calls.Count);
    }

    [Fact]
    public async Task Run_InterruptedSession_NewSessionWithProgressAndNoReview()
    {
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.Interrupted, "max_steps") { Progress = "half done" });

        var report = await Run(null, RunnerFixture.Task(T1));

        // RPL-022
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal("half done", _fx.Executor.Calls[1].Request.Brief.Progress);
        Assert.Single(_fx.Reviewer.Calls);
        Assert.Single(_fx.ProofFake.TestedShas);
        Assert.Equal(0, _fx.TaskState("T1").Attempts);
    }

    [Fact]
    public async Task Run_InterruptedEveryTime_BlocksAfterTheBound()
    {
        for (var i = 0; i < 3; i++)
            _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.Interrupted, "loop_guard"));

        var report = await Run(Manual, RunnerFixture.Task(T1));

        Assert.Equal(RunnerCodes.Interrupted, report.Code);
        Assert.Equal(3, _fx.Executor.Calls.Count);
        Assert.Empty(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Run_UnverifiedReview_ReviewedAgainWithoutAnAttempt()
    {
        _fx.Reviewer.Script.Enqueue(FakeReviewer.Unverified);

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(2, _fx.Reviewer.Calls.Count);
        Assert.Single(_fx.Executor.Calls);
        Assert.Equal(0, _fx.TaskState("T1").Attempts);
    }

    [Fact]
    public async Task Run_UnverifiedEveryTime_BlocksAfterBoundedRetries()
    {
        _fx.Reviewer.Default = FakeReviewer.Unverified;

        var report = await Run(Manual, RunnerFixture.Task(T1));

        Assert.Equal(RunnerCodes.ReviewUnverified, report.Code);
        Assert.Equal(3, _fx.Reviewer.Calls.Count);
        Assert.Equal(0, _fx.TaskState("T1").Attempts);
    }

    [Fact]
    public async Task Run_Question_ParksAndContinueCarriesTheNote()
    {
        _fx.Executor.Script.Enqueue(_ => new ExecutorOutcome(ExecutorEnd.NeedsYou, "question") { NeedsYou = NeedsYouKind.Question, Detail = "A or B?" });

        var first = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.NeedsYou, first.End);
        Assert.Equal("question", first.Code);
        var parked = _fx.TaskState("T1");
        Assert.Equal(0, parked.Attempts);
        Assert.Equal(["continue", "revise_task"], Unblock.OptionsFor(parked, TaskTier.Normal).Select(o => o.Id));
        Assert.Equal(RunEnd.NeedsYou, (await Run(null, RunnerFixture.Task(T1))).End); // still waiting

        var unblocked = _fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", "use B");
        Assert.True(unblocked.IsSuccess, unblocked.ToString());
        var second = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, second.End);
        Assert.Equal("use B", _fx.Executor.Calls[^1].Request.Brief.Note);
        Assert.Single(_fx.TaskState("T1").AttemptLog);
    }

    [Fact]
    public async Task Run_OldAcceptanceWait_TaskFileEditedAfterApproval_ParksAsExternalEdit_NeverIntegrated_M3_37()
    {
        // DLV-005 (M3-37 F-01): an old acceptance wait whose task file changed after approval is not integrated.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new RunnerOptions { CrashPoint = RunnerFixture.CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) },
            RunnerFixture.Task(T1)));
        _fx.ToOldAcceptanceWait("T1");

        var report = await Run(null, RunnerFixture.Task(T1, "edited"));

        Assert.Equal((RunEnd.NeedsYou, DeliveryCodes.ExternalEdit), (report.End, report.Code));
        Assert.Null(_fx.IntegrationCommit("T1"));
        var t = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.NeedsYou, DeliveryTaskStatus.Approved), (t.Status, t.ResumeStatus));
        Assert.Equal(NeedsYouKind.ExternalEdit, t.NeedsYou[^1].Kind);
    }

    [Fact]
    public async Task Run_OldSupervisedAcceptanceWait_IntegratedAsGuidedWould_M3_37()
    {
        // A state Supervised wrote before it left v1: the task was tested and approved and waits for an acceptance no screen asks
        // for any more. The run accepts it itself and integrates it, without trying or reviewing it again.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new RunnerOptions { CrashPoint = RunnerFixture.CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) },
            RunnerFixture.Task(T1)));
        _fx.ToOldAcceptanceWait("T1");

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.Single(_fx.Reviewer.Calls);
        Assert.Single(_fx.Executor.Calls);
        var t = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.Done, (string?)null), (t.Status, t.AcceptedSha));
    }

    [Fact]
    public async Task Run_SpecBudgetReached_ParksWithoutAnAttempt()
    {
        Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T0", "executor", "", "m", 50, 50, 1m)).IsSuccess);

        var report = await Run(new RunnerOptions { SpecBudget = new RunBudget(MaxUsd: 1m) }, RunnerFixture.Task(T1));

        Assert.Equal(RunEnd.NeedsYou, report.End);
        Assert.Equal(RunnerCodes.SpecBudget, report.Code);
        Assert.Empty(_fx.Executor.Calls);
        Assert.Equal(NeedsYouKind.Budget, _fx.TaskState("T1").NeedsYou.Single().Kind);
    }

    [Fact]
    public async Task Unblock_RetryHigherTier_ResetsAttemptsAndRaisesTheTier()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
        var never = new RunnerOptions { Escalation = TierEscalation.Never, AutoRetry = false };
        Assert.Equal(RunnerCodes.Rejections, (await Run(never, RunnerFixture.Task(T1))).Code);

        var applied = _fx.Runner(never).Unblock(RunnerFixture.Spec, T1, "retry_higher_tier", "try harder");

        Assert.True(applied.IsSuccess, applied.ToString());
        Assert.Equal(0, applied.Value.Attempts); // DLV-075
        var report = await Run(never, RunnerFixture.Task(T1));
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(TaskTier.Complex, _fx.Executor.Calls[^1].Tier);
        Assert.Equal("try harder", _fx.Executor.Calls[^1].Request.Brief.Note);
        Assert.Equal(3, _fx.Reviewer.Calls.Count(c => c.ExecutorTier == Core.Binding.Tier.Standard));
    }

    [Fact]
    public async Task Run_DependencyDoneWithoutCommitOrBranch_BlocksDoneWithoutCommit()
    {
        _fx.SetState(new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.Done }, new TaskState { TaskId = "T2" });

        var report = await Run();

        // DLV-001/081 (M2-12): nothing to reintegrate from, so the human decides; the dependent never runs (DLV-003).
        Assert.Equal((RunEnd.Blocked, RunnerCodes.DoneWithoutCommit, "T1"), (report.End, report.Code, report.TaskId));
        Assert.Empty(_fx.Executor.Calls);
        Assert.Equal(DeliveryTaskStatus.Todo, _fx.TaskState("T2").Status);
    }

    [Fact]
    public async Task Run_TaskFileEditedAfterApproval_ParksAsExternalEdit()
    {
        _fx.SetState(new TaskState { TaskId = "T1", ApprovalHash = "aaaa" });

        var report = await Run(null, RunnerFixture.Task(T1, "bbbb"));

        Assert.Equal(DeliveryCodes.ExternalEdit, report.Code);
        Assert.Empty(_fx.Executor.Calls);
    }

    [Fact]
    public async Task Run_TaskWithoutApprovalHash_ParksAsExternalEdit()
    {
        _fx.SetState(new TaskState { TaskId = "T1" });

        var report = await Run(null, RunnerFixture.Task(T1));

        // DLV-005, fail closed: an unapproved task file never runs.
        Assert.Equal(DeliveryCodes.ExternalEdit, report.Code);
        Assert.Empty(_fx.Executor.Calls);
    }

    [Fact]
    public async Task Run_LockHeld_StopsWithoutWriting()
    {
        var before = _fx.Store.Load(RunnerFixture.Spec).Value.Hash;
        using var held = RunLock.Acquire(new DeliveryPaths(_fx.Main.WorkingDirectory!).LockFile(RunnerFixture.Spec), new SystemProcessProbe()).Value;

        var report = await Run(null, RunnerFixture.Task(T1));

        Assert.Equal(DeliveryCodes.LockHeld, report.Code);
        Assert.Equal(before, _fx.Store.Load(RunnerFixture.Spec).Value.Hash);
    }

    public static TheoryData<string> CrashPoints => [.. RunnerCrashPoints.All];

    [Theory]
    [MemberData(nameof(CrashPoints))]
    public async Task Run_KilledAtCrashPoint_NextRunEndsTheSame(string point)
    {
        var crashed = false;
        var options = new RunnerOptions
        {
            CrashPoint = p =>
            {
                if (p == point && !crashed)
                {
                    crashed = true;
                    throw new InvalidOperationException("killed at " + p);
                }
            },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));

        var report = await Run(options);

        Assert.True(crashed);
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.NotNull(_fx.IntegrationCommit("T2"));
        Assert.All(_fx.State().Tasks, t => Assert.Equal(0, t.Attempts));
        Assert.All(_fx.State().Tasks, t => Assert.Single(t.AttemptLog));
    }
}
