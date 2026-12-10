using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// M3-07 with M2-29: the app and the command line share the runner's project lock. Whichever comes second is refused with
/// a code and the spec that holds the project; nothing it would have written is written. The CLI side is the same Hosting
/// service the CLI's <c>deliver</c> runs, in this process (the lock compares the PID and its start time, so it is held).
/// </summary>
public sealed class ProjectSessionLockTests : IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    [Fact]
    public async Task Open_WhileTheCliDelivers_IsRefusedNamingTheActiveSpec_M2_29()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var cli = _box.CliDeliver("021");
        await _box.Gate.Entered; // the CLI holds both locks and waits on its first model call
        var before = File.ReadAllText(_box.Paths.StateFile("021"));
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);

        session.Open();
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
        Assert.Equal(new SessionError(DeliveryCodes.LockHeld, seen.Last.Error!.Detail, "021"), seen.Last.Error);
        Assert.Contains("'021'", seen.Last.Error.Detail, StringComparison.Ordinal);
        Assert.Empty(seen.Delivery);
        Assert.Equal(before, File.ReadAllText(_box.Paths.StateFile("021")));
        _box.Gate.Open();
        Assert.Equal(RunEnd.Completed, (await cli).End); // the CLI's run was never disturbed
    }

    [Fact]
    public async Task Start_WhileTheCliDelivers_IsRefusedByTheRunnersLockNamingTheActiveSpec_M2_29()
    {
        _box.Approve("021");
        _box.Approve("022");
        _box.Gate.Arm();
        var cli = _box.CliDeliver("021");
        await _box.Gate.Entered;
        await using var session = _box.Session(_ui);

        // The same spec: the runner's plain lock_held (its text names a PID); the session names the spec.
        session.Start("021");
        await session.Completion;
        var same = session.Status;
        var other = session.Start("022");
        await session.Completion;
        var second = session.Status;

        Assert.True(other.IsSuccess);
        Assert.Equal((DeliveryCodes.LockHeld, "021"), (same.Error!.Code, same.Error.ActiveSpecId));
        Assert.Equal(RunEnd.Stopped, same.LastReport!.End);
        // Another spec: one feature delivers at a time, the refusal names the one that holds the project.
        Assert.Equal((RunnerCodes.AnotherFeatureActive, "021"), (second.Error!.Code, second.Error.ActiveSpecId));
        Assert.Contains("'021'", second.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(SessionPhase.Idle, second.Phase);
        Assert.False(File.Exists(_box.Paths.StateFile("022")) && _box.State("022").Delivering);
        _box.Gate.Open();
        Assert.Equal(RunEnd.Completed, (await cli).End);
    }

    [Fact]
    public async Task CliDeliver_WhileTheAppDelivers_IsRefusedNamingTheActiveSpec_M2_29()
    {
        _box.Approve("021");
        _box.Approve("022");
        _box.Gate.Arm();
        await using var session = _box.Session(_ui);
        session.Start("021");
        await _box.Gate.Entered; // the app's run holds both locks

        var otherSpec = await _box.CliDeliver("022");
        var sameSpec = await _box.CliDeliver("021");

        Assert.Equal((RunEnd.Stopped, RunnerCodes.AnotherFeatureActive), (otherSpec.End, otherSpec.Code));
        Assert.Contains("'021'", otherSpec.Detail, StringComparison.Ordinal);
        Assert.Equal((RunEnd.Stopped, DeliveryCodes.LockHeld), (sameSpec.End, sameSpec.Code));
        Assert.Equal(SessionPhase.Running, session.Status.Phase);
        _box.Gate.Open();
        await session.Completion;
        Assert.Equal(RunEnd.Completed, session.Status.LastReport!.End);
        Assert.Null(session.Status.Error);
        Assert.False(_box.AnyLockLive());
    }

    [Fact]
    public async Task Start_AnotherSpecWhileOneIsBlockedNotRunning_IsRefusedNamingIt_M2_29()
    {
        _box.Approve("021");
        _box.Approve("022");
        var state = _box.State("021");
        // 021 started and BLOCKED (no run live): it holds the project until a human answers it.
        new StateStore(_box.Paths).Save(state with { Status = SpecStatus.Blocked, Delivering = true }, new StateStore(_box.Paths).Load("021").Value.Hash);
        await using var session = _box.Session(_ui);

        session.Start("022");
        await session.Completion;

        Assert.Equal((RunnerCodes.AnotherFeatureActive, "021"), (session.Status.Error!.Code, session.Status.Error.ActiveSpecId));
    }

    public void Dispose()
    {
        _ui.Dispose();
        _box.Dispose();
    }
}
