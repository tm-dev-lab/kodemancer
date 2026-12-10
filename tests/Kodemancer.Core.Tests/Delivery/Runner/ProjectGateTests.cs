using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M2-29: one feature (spec) delivers at a time per project.</summary>
public sealed class ProjectGateTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    public ProjectGateTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private void SetOther(string spec, SpecStatus status, bool delivering = true, DeliveryTaskStatus task = DeliveryTaskStatus.Todo) =>
        Assert.True(_fx.Store.Save(new SpecState
        {
            SpecId = spec, Status = status, Delivering = delivering, Tasks = [new TaskState { TaskId = "T1", Status = task }],
        }, null).IsSuccess);

    private Task<RunReport> Run() =>
        _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None);

    [Theory]
    [InlineData(SpecStatus.InProgress, DeliveryTaskStatus.InProgress, "(IN_PROGRESS)", false)]
    [InlineData(SpecStatus.Blocked, DeliveryTaskStatus.Blocked, "(BLOCKED)", true)]
    [InlineData(SpecStatus.InProgress, DeliveryTaskStatus.NeedsYou, "(NEEDS_YOU)", true)]
    public async Task Run_NotStartedWhileOtherSpecActive_RefusedWithAdviceForItsLabel(SpecStatus status, DeliveryTaskStatus task, string label, bool answer)
    {
        SetOther("A", status, task: task);

        var report = await Run();

        Assert.Equal(RunEnd.Stopped, report.End);
        Assert.Equal(RunnerCodes.AnotherFeatureActive, report.Code);
        Assert.Contains("spec 'A' is active " + label, report.Detail, StringComparison.Ordinal);
        Assert.Contains("'S1' cannot start", report.Detail, StringComparison.Ordinal);
        Assert.Equal(answer, report.Detail!.Contains("`kodemancer unblock A <task> --option <id>`", StringComparison.Ordinal));
        Assert.Equal(answer, report.Detail.Contains("`kodemancer status A`", StringComparison.Ordinal));
        Assert.Equal(!answer, report.Detail.Contains("`kodemancer deliver A`", StringComparison.Ordinal));
        Assert.DoesNotContain("delete", report.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DeliveryTaskStatus.Todo, _fx.TaskState("T1").Status);
        Assert.False(File.Exists(Path.Combine(_fx.Paths.StateDir, ProjectGate.LockName)));
    }

    [Fact]
    public async Task Run_OtherSpecParkedByAutonomous_NextFeatureStartsAndTheParkedOneCanStillBeAnswered_M3_24()
    {
        Assert.True(_fx.Store.Save(new SpecState
        {
            SpecId = "A", Status = SpecStatus.Blocked, Delivering = true, Tasks = [new TaskState { TaskId = "T1", Status = DeliveryTaskStatus.Blocked }],
            Parked = new Core.Delivery.Autonomy.FeaturePark("rejections", "T1", DateTimeOffset.UnixEpoch),
        }, null).IsSuccess);

        var report = await Run();

        // (7) the parked feature does not hold the slot; it stays active for itself, so its answer and its resume pass the gate.
        Assert.Equal(RunEnd.Completed, report.End);
        var a = _fx.Store.Load("A").Value.State!;
        Assert.True(ProjectGate.IsActive(a));
        Assert.False(ProjectGate.HoldsSlot(a));
        Assert.True(ProjectGate.Enter(_fx.Paths, "A", new SystemProcessProbe()).TryGetValue(out var held));
        held.Dispose();
    }

    [Fact]
    public async Task Run_OtherSpecRunning_RefusedAsRunning()
    {
        SetOther("A", SpecStatus.InProgress, task: DeliveryTaskStatus.InProgress);
        using var running = RunLock.Acquire(_fx.Paths.LockFile("A"), new SystemProcessProbe()).Value;

        var report = await Run();

        Assert.Equal(RunnerCodes.AnotherFeatureActive, report.Code);
        Assert.Contains("'A' is active (RUNNING)", report.Detail, StringComparison.Ordinal);
        Assert.Contains("wait for its run to end", report.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("unblock", report.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_OtherSpecCompletedOrOnlyApproved_Proceeds()
    {
        SetOther("A", SpecStatus.Completed, task: DeliveryTaskStatus.Done);
        SetOther("B", SpecStatus.InProgress, delivering: false);

        Assert.Equal(RunEnd.Completed, (await Run()).End);
        Assert.False(File.Exists(Path.Combine(_fx.Paths.StateDir, ProjectGate.LockName)));
    }

    [Fact]
    public async Task Run_OwnSpecActive_Resumes()
    {
        Assert.True(_fx.Store.Save(_fx.State() with { Status = SpecStatus.Blocked, Delivering = true }, _fx.Store.Load(RunnerFixture.Spec).Value.Hash).IsSuccess);

        Assert.Equal(RunEnd.Completed, (await Run()).End);
    }

    [Theory]
    [InlineData(SpecStatus.InProgress, false, DeliveryTaskStatus.Todo, 0, false)] // approved, never ran: queued
    [InlineData(SpecStatus.InProgress, false, DeliveryTaskStatus.InProgress, 0, true)] // before M2-29: a task past TODO
    [InlineData(SpecStatus.InProgress, false, DeliveryTaskStatus.Todo, 1, true)] // before M2-29: a task that was attempted
    [InlineData(SpecStatus.Blocked, false, DeliveryTaskStatus.Todo, 0, true)] // before M2-29: BLOCKED
    [InlineData(SpecStatus.InProgress, true, DeliveryTaskStatus.Todo, 0, true)] // M2-29: delivery started
    [InlineData(SpecStatus.Completed, false, DeliveryTaskStatus.Done, 0, false)]
    [InlineData(SpecStatus.Completed, true, DeliveryTaskStatus.Done, 0, false)]
    public void IsActive_LegacyClauseAndDeliveringFlag(SpecStatus status, bool delivering, DeliveryTaskStatus task, int attempts, bool active) =>
        Assert.Equal(active, ProjectGate.IsActive(new SpecState
        {
            SpecId = "A", Status = status, Delivering = delivering, Tasks = [new TaskState { TaskId = "T1", Status = task, Attempts = attempts }],
        }));

    [Fact]
    public async Task TwoStartedSpecs_EachResumesAndAnswers_OneRunAtATime()
    {
        // A predates M2-29 (no Delivering flag, a task past TODO); S1 is BLOCKED. Neither may lock the other out.
        SetOther("A", SpecStatus.InProgress, delivering: false, task: DeliveryTaskStatus.InProgress);
        Assert.True(_fx.Store.Save(_fx.State() with { Status = SpecStatus.Blocked, Delivering = true }, _fx.Store.Load(RunnerFixture.Spec).Value.Hash).IsSuccess);
        var probe = new SystemProcessProbe();

        // A's run (project lock, then its spec lock) holds the project: S1 waits for that run, it is not refused for good.
        var a = ProjectGate.Enter(_fx.Paths, "A", probe);
        Assert.True(a.IsSuccess, a.IsSuccess ? null : a.Error.ToString());
        var aSpec = RunLock.Acquire(_fx.Paths.LockFile("A"), probe).Value;
        var busy = ProjectGate.Enter(_fx.Paths, RunnerFixture.Spec, probe);
        Assert.False(busy.IsSuccess);
        Assert.Equal(DeliveryCodes.LockHeld, busy.Error.Code);
        Assert.Contains("spec 'A' is running and holds the project lock", busy.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("run 'S1' again when that run ends", busy.Error.Detail, StringComparison.Ordinal);
        aSpec.Dispose();
        a.Value.Dispose();

        // A's run ended: S1 resumes to the end while A is still active, and A can then resume too.
        Assert.Equal(RunEnd.Completed, (await Run()).End);
        Assert.True(ProjectGate.IsActive(_fx.Store.Load("A").Value.State!));
        var again = ProjectGate.Enter(_fx.Paths, "A", probe);
        Assert.True(again.IsSuccess, again.IsSuccess ? null : again.Error.ToString());
        again.Value.Dispose();
    }

    [Fact]
    public void Unblock_BlockedSpecWhileAnotherIsActive_Applies()
    {
        SetOther("A", SpecStatus.Blocked, task: DeliveryTaskStatus.Blocked);
        var blocked = _fx.TaskState("T1") with
        {
            Status = DeliveryTaskStatus.Blocked, Attempts = 3, Block = new BlockInfo(RunnerCodes.Rejections, BlockClass.Quality, "three rejections"),
        };
        Assert.True(_fx.Store.Save(_fx.State() with { Status = SpecStatus.Blocked, Delivering = true, Tasks = [blocked] },
            _fx.Store.Load(RunnerFixture.Spec).Value.Hash).IsSuccess);

        var applied = _fx.Runner().Unblock(RunnerFixture.Spec, RunnerFixture.Doc("T1"), "retry", null);

        Assert.True(applied.IsSuccess, applied.IsSuccess ? null : applied.Error.ToString());
        Assert.Equal(DeliveryTaskStatus.Todo, _fx.TaskState("T1").Status);
        Assert.False(File.Exists(Path.Combine(_fx.Paths.StateDir, ProjectGate.LockName)));
    }

    [Fact]
    public void Enter_NotStartedWhileOtherRunHoldsProject_RefusedAsRunning()
    {
        SetOther("A", SpecStatus.InProgress, task: DeliveryTaskStatus.InProgress);
        var probe = new SystemProcessProbe();
        using var project = ProjectGate.Enter(_fx.Paths, "A", probe).Value;
        using var aSpec = RunLock.Acquire(_fx.Paths.LockFile("A"), probe).Value;

        var refused = ProjectGate.Enter(_fx.Paths, RunnerFixture.Spec, probe);

        Assert.Equal(RunnerCodes.AnotherFeatureActive, refused.Error.Code);
        Assert.Contains("'A' is active (RUNNING)", refused.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Enter_ProjectLockHeldBeforeAnySpecLock_NamesTheProjectLock()
    {
        var probe = new SystemProcessProbe();
        using var project = ProjectGate.Enter(_fx.Paths, "A", probe).Value;

        var busy = ProjectGate.Enter(_fx.Paths, RunnerFixture.Spec, probe);

        Assert.Equal(DeliveryCodes.LockHeld, busy.Error.Code);
        Assert.Contains("holds the project lock", busy.Error.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("this spec", busy.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void FindActive_SpecIdComparedAsPaths()
    {
        SetOther("A", SpecStatus.Blocked, task: DeliveryTaskStatus.Blocked);

        var found = ProjectGate.FindActive(_fx.Paths, except: "a");

        Assert.Equal(OperatingSystem.IsWindows(), ProjectGate.SameSpec("A", "a"));
        Assert.True(ProjectGate.SameSpec("A", "A"));
        Assert.Equal(OperatingSystem.IsWindows() ? null : "A", found.Value?.SpecId);
        Assert.Equal(FeatureActivity.Blocked, ProjectGate.FindActive(_fx.Paths).Value?.Status);
    }

    [Fact]
    public void Enter_ConcurrentDifferentSpecs_ExactlyOneProceeds()
    {
        var results = new Result<RunLock, DeliveryError>[8];
        Parallel.For(0, results.Length, i => results[i] = ProjectGate.Enter(_fx.Paths, "S" + i, new SystemProcessProbe()));
        try
        {
            Assert.Single(results, r => r.IsSuccess);
        }
        finally
        {
            foreach (var r in results.Where(r => r.IsSuccess))
                r.Value.Dispose();
        }
    }

    [Fact]
    public void Enter_DeadHolder_TakenOver()
    {
        _ = RunLock.Acquire(Path.Combine(_fx.Paths.StateDir, ProjectGate.LockName), new DeadProbe()).Value;

        var entered = ProjectGate.Enter(_fx.Paths, "B", new SystemProcessProbe());

        Assert.True(entered.IsSuccess);
        Assert.NotNull(entered.Value.Takeover);
        entered.Value.Dispose();
    }

    private sealed class DeadProbe : IProcessProbe
    {
        public int CurrentPid => int.MaxValue - 1;

        public DateTimeOffset? StartTimeOf(int pid) => DateTimeOffset.UnixEpoch;
    }
}
