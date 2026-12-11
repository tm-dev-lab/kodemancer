using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>M3-08: when the active feature reaches COMPLETED, the next approved one in queue order starts on the same launch path.</summary>
public sealed class ProjectSessionQueueTests : IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    public void Dispose() => _box.Dispose();

    [Fact]
    public async Task Start_ActiveCompletes_NextApprovedStartsByItself()
    {
        _box.Approve("021");
        _box.Approve("022");
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);

        Assert.True(session.Start("021").IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status);
        Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.Opening, SessionPhase.Running, SessionPhase.Idle], seen.Phases);
        Assert.Equal("022", seen.Last!.SpecId);
        Assert.Equal(RunEnd.Completed, seen.Last.LastReport!.End);
        Assert.Null(seen.Last.Error);
    }

    [Fact]
    public async Task Start_NoOtherApproved_StaysIdleAndTheRestStaysQueued()
    {
        _box.Approve("022");
        await using var session = _box.Session(_ui);

        Assert.True(session.Start("022").IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SessionPhase.Idle, session.Status.Phase);
        Assert.Equal("022", session.Status.SpecId);
        Assert.Equal(["021"], QueueOrder.Order(_box.Paths).Value.Order); // never approved: it waits
    }

    [Fact]
    public async Task Start_HandoffNotDelivered_HoldsTheQueueAndKeepsTheReport()
    {
        _box.Approve("021");
        _box.Approve("022");
        // M3-39: the person's own t1.txt, not committed, while the feature writes t1.txt too: the hand-off asks which version
        // goes in and leaves the base as is (a file only the person changed, such as README.md, no longer holds it).
        _box.Repo.Write("t1.txt", "the user's own t1, not committed\n");
        var waiting = File.ReadAllBytes(_box.Paths.StateFile("022"));
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);

        Assert.True(session.Start("021").IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
        Assert.False(_box.State("021").Handoff!.IsDelivered);
        Assert.True(_box.State("021").Handoff!.IsSameFile);
        Assert.Equal(waiting, File.ReadAllBytes(_box.Paths.StateFile("022"))); // 022 never started
        Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.Idle], seen.Phases);
        Assert.Equal("021", seen.Last!.SpecId);
        Assert.Equal(RunEnd.Completed, seen.Last.LastReport!.End);
        Assert.False(seen.Last.LastReport.Handoff!.IsDelivered);
        Assert.Null(seen.Last.Error);
        Assert.Contains("022", QueueOrder.Order(_box.Paths).Value.Order); // still queued, visible
    }

    /// <summary>M3-28: the app approves a plan and nothing is active: the session starts the first approved feature in queue order.</summary>
    [Fact]
    public async Task StartNext_NothingActive_StartsTheFirstApprovedInQueueOrder()
    {
        _box.Approve("022");
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);

        Assert.True(session.StartNext().IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SpecStatus.Completed, _box.State("022").Status);
        Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.Idle], seen.Phases);
        Assert.Null(seen.Last!.Error);
    }

    [Fact]
    public async Task StartNext_NothingApproved_StaysIdleAndStartsNothing()
    {
        await using var session = _box.Session(_ui);

        Assert.True(session.StartNext().IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SessionPhase.Idle, session.Status.Phase);
        Assert.Null(session.Status.Error);
        Assert.False(_box.AnyLockLive());
    }

    /// <summary>M3-24 (9) and M3-28: a paused project starts nothing from the queue; Resume with the queue starts it.</summary>
    [Fact]
    public async Task StartNext_Paused_StartsNothing_ResumeWithTheQueueStartsIt()
    {
        _box.Approve("022");
        Assert.Null(ProjectPause.Pause(_box.Paths, DateTimeOffset.UtcNow));
        var waiting = File.ReadAllBytes(_box.Paths.StateFile("022"));
        await using var session = _box.Session(_ui);

        Assert.True(session.StartNext().IsSuccess);
        await session.Completion;
        _ui.Drain();
        Assert.Equal(waiting, File.ReadAllBytes(_box.Paths.StateFile("022")));
        Assert.Equal(SessionPhase.Idle, session.Status.Phase);

        Assert.True(session.Resume(startQueue: true).IsSuccess);
        await session.Completion;
        _ui.Drain();

        Assert.False(ProjectPause.IsPaused(_box.Paths));
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status);
    }
}
