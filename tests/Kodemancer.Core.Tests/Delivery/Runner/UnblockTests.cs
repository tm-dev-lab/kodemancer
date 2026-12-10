using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Runner;

public sealed class UnblockTests
{
    private static TaskState Blocked(BlockClass cls, TaskTier lastTier = TaskTier.Normal) => new()
    {
        TaskId = "T1",
        Status = DeliveryTaskStatus.Blocked,
        Attempts = 3,
        RejectedShas = [new string('a', 40)],
        Block = new BlockInfo("x", cls, "detail"),
        AttemptLog = [new AttemptRecord(1, lastTier, "m", DateTimeOffset.UnixEpoch)],
    };

    [Theory]
    [InlineData(TaskTier.Simple, 0, TierEscalation.EveryRejection, TaskTier.Simple)]
    [InlineData(TaskTier.Simple, 1, TierEscalation.EveryRejection, TaskTier.Normal)]
    [InlineData(TaskTier.Normal, 2, TierEscalation.EveryRejection, TaskTier.Complex)]
    [InlineData(TaskTier.Simple, 1, TierEscalation.FromSecondRejection, TaskTier.Simple)]
    [InlineData(TaskTier.Simple, 2, TierEscalation.FromSecondRejection, TaskTier.Normal)]
    [InlineData(TaskTier.Normal, 2, TierEscalation.Never, TaskTier.Normal)]
    public void TierPolicy_For_FollowsThePolicyCappedAtComplex(TaskTier planned, int attempts, TierEscalation policy, TaskTier expected) =>
        Assert.Equal(expected, TierPolicy.For(planned, attempts, policy));

    [Fact]
    public void TierPolicy_For_NeverBelowTheHumanFloor() =>
        Assert.Equal(TaskTier.Complex, TierPolicy.For(TaskTier.Simple, 0, TierEscalation.EveryRejection, TaskTier.Complex));

    [Fact]
    public void OptionsFor_EnvironmentalBlock_RetryAndRevise() =>
        Assert.Equal(["retry", "revise_task"], Unblock.OptionsFor(Blocked(BlockClass.Environmental), TaskTier.Normal).Select(o => o.Id));

    [Fact]
    public void OptionsFor_QualityBlockOnComplex_NoHigherTier() =>
        Assert.Equal(["retry", "revise_task"], Unblock.OptionsFor(Blocked(BlockClass.Quality, TaskTier.Complex), TaskTier.Normal).Select(o => o.Id));

    [Fact]
    public void OptionsFor_TaskNotWaiting_None() =>
        Assert.Empty(Unblock.OptionsFor(new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.InProgress }, TaskTier.Normal));

    [Fact]
    public void Apply_Retry_ReopensKeepingHistoryAndFailure()
    {
        var failure = FailureSignature.From(1, false, 0, "boom");
        var task = Blocked(BlockClass.Quality) with { LastFailure = failure, Findings = [new Finding("F-1", FindingSeverity.High, "a", "b", "c", "d", FindingStatus.Open)] };

        var reopened = Unblock.Apply(task, TaskTier.Normal, "retry", "note").Value;

        // DLV-075
        Assert.Equal(DeliveryTaskStatus.Todo, reopened.Status);
        Assert.Equal(0, reopened.Attempts);
        Assert.Empty(reopened.RejectedShas);
        Assert.Null(reopened.Block);
        Assert.Null(reopened.TierFloor);
        Assert.Single(reopened.Findings);
        Assert.Single(reopened.AttemptLog);
        Assert.True(failure.SameAs(reopened.LastFailure));
        Assert.Equal("note", reopened.Note);
    }

    [Fact]
    public void Apply_UnknownOption_Coded()
    {
        var result = Unblock.Apply(Blocked(BlockClass.Environmental), TaskTier.Normal, "retry_higher_tier", null);

        Assert.Equal(RunnerCodes.UnknownOption, result.Error.Code);
    }

    [Fact]
    public void Apply_TaskNotWaiting_Coded() =>
        Assert.Equal(RunnerCodes.NotWaiting,
            Unblock.Apply(new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.Done }, TaskTier.Normal, "retry", null).Error.Code);

    [Fact]
    public void StateStore_RunnerFields_RoundTrip()
    {
        var dir = Directory.CreateTempSubdirectory("kodemancer-runner-");
        try
        {
            var store = new StateStore(new DeliveryPaths(dir.FullName));
            var task = Blocked(BlockClass.Quality) with
            {
                LastFailure = FailureSignature.From(1, false, 0, "boom"),
                LastResult = RunnerFixture.Result(),
                Contested = ["F-1"],
                ResumeStatus = DeliveryTaskStatus.Approved,
                TierFloor = TaskTier.Complex,
            };
            task = task with { Block = task.Block! with { Options = Unblock.OptionsFor(task, TaskTier.Normal) } };
            Assert.True(store.Save(new SpecState { SpecId = "S1", Status = SpecStatus.Blocked, Tasks = [task] }, null).IsSuccess);

            var loaded = store.Load("S1").Value.State!.Tasks.Single();

            Assert.True(task.LastFailure!.SameAs(loaded.LastFailure));
            Assert.Equal(["retry", "retry_higher_tier", "revise_task"], loaded.Block!.Options.Select(o => o.Id));
            Assert.Equal("done", loaded.LastResult!.Summary);
            Assert.Equal(["F-1"], loaded.Contested);
            Assert.Equal(DeliveryTaskStatus.Approved, loaded.ResumeStatus);
            Assert.Equal(TaskTier.Complex, loaded.TierFloor);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
