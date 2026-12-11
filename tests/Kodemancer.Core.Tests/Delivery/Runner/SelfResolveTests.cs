using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-36 (owner, 2026-12-11, "the app resolves it itself"): what the run settles before it asks the person. A stuck task gets
/// one automatic retry, on a stronger model where one is configured, durable across kills and bounded by the spending limit;
/// weakened checks are rejected and redone in Guided too, an old wait on them included.
/// </summary>
public sealed class SelfResolveTests : IDisposable
{
    private readonly RunnerFixture _fx = new();
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    public SelfResolveTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private Task<RunReport> Run(RunnerOptions? options = null) =>
        _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);

    private void RejectThreeTimes()
    {
        for (var i = 0; i < 3; i++)
            _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);
    }

    [Fact]
    public async Task Run_GuidedStuck_RetriedOnceAloneOnAStrongerModel_ThenDelivered()
    {
        RejectThreeTimes();
        var never = new RunnerOptions { Escalation = TierEscalation.Never };

        var report = await Run(never);

        // Three rejections block the task; the app tries once more by itself, one tier up (another model), and it passes.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(4, _fx.Executor.Calls.Count);
        Assert.Equal(TaskTier.Complex, _fx.Executor.Calls[^1].Tier);
        var t = _fx.TaskState("T1");
        Assert.True(t.AutoRetried);
        Assert.Null(t.Rewrite); // Guided: the task the person approved is kept as it is
        Assert.Empty(t.DecidedAlone);
        Assert.Equal(3, _fx.Executor.Calls[^1].Request.Brief.OpenFindings.Count); // the findings go with the retry
        Assert.NotNull(_fx.IntegrationCommit("T1"));
    }

    [Fact]
    public async Task Run_GuidedStuckAgainAfterTheRetry_AsksThePerson()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;

        var report = await Run();

        // One automatic retry only (DLV-070 still caps the rejections); then the person is asked.
        Assert.Equal((RunEnd.Blocked, RunnerCodes.Rejections), (report.End, report.Code));
        Assert.Equal(4, _fx.Executor.Calls.Count);
        var t = _fx.TaskState("T1");
        Assert.Equal((3, true), (t.Attempts, t.AutoRetried));
        Assert.Equal(DeliveryTaskStatus.Blocked, t.Status);

        Assert.Equal(RunEnd.Blocked, (await Run()).End); // a later run does not try alone again
        Assert.Equal(4, _fx.Executor.Calls.Count);
    }

    [Fact]
    public async Task Run_StrongerTierBindsTheSameModel_RetriesOnTheSameTier()
    {
        RejectThreeTimes();
        _fx.Executor.Models = tier => tier == TaskTier.Simple ? "small" : "only-one";

        await Run(new RunnerOptions { Escalation = TierEscalation.Never });

        // No stronger model is configured above Normal: the retry stays on Normal rather than pay for the same model one tier up.
        Assert.Equal(TaskTier.Normal, _fx.Executor.Calls[^1].Tier);
        Assert.Equal(TaskTier.Normal, _fx.TaskState("T1").TierFloor);
    }

    [Fact]
    public async Task Run_KilledAfterTheRetryWasMarked_NeverRetriedTwice()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        var killed = false;
        var options = new RunnerOptions
        {
            CrashPoint = p =>
            {
                if (p == RunnerCrashPoints.AfterAutoRetryMarked && !killed)
                {
                    killed = true;
                    throw new InvalidOperationException("killed");
                }
            },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));
        Assert.True(_fx.TaskState("T1").AutoRetried);
        Assert.Equal(DeliveryTaskStatus.Blocked, _fx.TaskState("T1").Status);

        var report = await Run(options);

        // The marker was saved before anything was spent: the resumed run asks the person instead of paying for a second retry.
        Assert.Equal(RunEnd.Blocked, report.End);
        Assert.Equal(3, _fx.Executor.Calls.Count);
    }

    [Fact]
    public async Task Run_StuckWithTheLimitReached_WaitsOnTheLimit_RaisedThenRetried()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        var cap = new RunnerOptions { SpecBudget = new RunBudget(MaxUsd: 1m), MaxAttempts = 1 };
        _fx.Reviewer.Script.Enqueue(r =>
        {
            Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T1", "reviewer", "", "m", 1, 1, 1m)).IsSuccess);
            return _fx.Reviewer.Reject(r);
        });

        var report = await Run(cap);

        // Retries spend real money: at the person's limit the task waits on the limit, not on the stuck question.
        Assert.Equal((RunEnd.NeedsYou, RunnerCodes.SpecBudget, NeedsYouKind.Budget), (report.End, report.Code, report.Wait));
        var t = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.NeedsYou, DeliveryTaskStatus.Blocked, false), (t.Status, t.ResumeStatus, t.AutoRetried));
        Assert.Single(_fx.Executor.Calls);

        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", null).IsSuccess);
        _fx.Reviewer.Default = FakeReviewer.Approve;
        var raised = await Run(cap with { SpecBudget = new RunBudget(MaxUsd: 5m) });

        Assert.Equal(RunEnd.Completed, raised.End);
        Assert.Equal(2, _fx.Executor.Calls.Count);
        Assert.True(_fx.TaskState("T1").AutoRetried);
    }

    [Fact]
    public async Task Unblock_PersonsRetry_ClearsTheMarker_SoAStuckTaskIsRetriedAloneAgain()
    {
        _fx.Reviewer.Default = _fx.Reviewer.Reject;
        await Run();
        Assert.True(_fx.TaskState("T1").AutoRetried);

        var applied = _fx.Runner().Unblock(RunnerFixture.Spec, T1, "retry", "smaller steps");

        Assert.True(applied.IsSuccess, applied.ToString());
        Assert.False(applied.Value.AutoRetried);
    }

    [Fact]
    public async Task Run_GuidedWeakenedChecks_RejectedAndRedone_NeverAskedNorIntegratedWeakened()
    {
        _fx.Reviewer.Script.Enqueue(FakeReviewer.ApproveWeakened);

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        var t = _fx.TaskState("T1");
        Assert.Empty(t.NeedsYou);
        Assert.Equal(1, t.Attempts);
        Assert.Equal(FindingStatus.Resolved, t.Findings.Single(f => f.Id == "WC-1").Status);
        Assert.Equal("WC-1", Assert.Single(_fx.Executor.Calls[1].Request.Brief.OpenFindings).Id);
        Assert.NotEqual(_fx.Reviewer.Calls[0].Evidence.TestedSha, t.ReviewedSha);
    }

    [Fact]
    public async Task Run_OldWeakenedChecksWait_RedoneByItself_AndNeverAccepted()
    {
        var weakened = new TaskState
        {
            TaskId = "T1",
            ApprovalHash = "h",
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Approved,
            ReviewedSha = new string('a', 40),
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.WeakenedChecks, "weakened_checks: weaker", DateTimeOffset.UnixEpoch)],
        };
        _fx.SetState(weakened);

        Assert.Equal(["retry"], Unblock.OptionsFor(weakened, TaskTier.Normal).Select(o => o.Id));
        Assert.Equal(RunnerCodes.UnknownOption, _fx.Runner().Unblock(RunnerFixture.Spec, T1, "accept", null).Error.Code);

        var report = await Run();

        // An earlier version asked the person to accept it; now the run redoes it with the finding.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal("WC-1", Assert.Single(_fx.Executor.Calls.Single().Request.Brief.OpenFindings).Id);
        Assert.Equal(FindingStatus.Resolved, _fx.TaskState("T1").Findings.Single().Status);
    }

    [Fact]
    public async Task Run_OldWeakenedChecksWait_TaskFileEditedAfterApproval_ParksAsExternalEdit_M3_37()
    {
        // DLV-005 (M3-37 F-01): the redo never runs an edited task file; it waits for the approval, finding kept.
        _fx.SetState(new TaskState
        {
            TaskId = "T1",
            ApprovalHash = "aaaa",
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Approved,
            ReviewedSha = new string('a', 40),
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.WeakenedChecks, "weakened_checks: weaker", DateTimeOffset.UnixEpoch)],
        });

        var report = await Run();

        Assert.Equal((RunEnd.NeedsYou, DeliveryCodes.ExternalEdit), (report.End, report.Code));
        Assert.Empty(_fx.Executor.Calls);
        Assert.Null(_fx.IntegrationCommit("T1"));
        var t = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.NeedsYou, DeliveryTaskStatus.ChangesRequested), (t.Status, t.ResumeStatus));
        Assert.Equal(NeedsYouKind.ExternalEdit, t.NeedsYou[^1].Kind);
        Assert.Equal("WC-1", Assert.Single(t.Findings).Id);
    }
}
