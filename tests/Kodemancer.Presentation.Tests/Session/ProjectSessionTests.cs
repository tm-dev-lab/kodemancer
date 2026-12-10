using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>M3-07: the in-process host runs the real Hosting composition; open reconciles then resumes; all of it reaches the UI thread in order.</summary>
public sealed class ProjectSessionTests : IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    private async Task<SessionRecorder> RunToEnd(ProjectSession session, Func<ProjectSession, Result<SessionStatus, SessionError>> start)
    {
        var seen = new SessionRecorder(session, _ui);
        var started = start(session);
        Assert.True(started.IsSuccess, started.IsSuccess ? null : started.Error.ToString());
        await session.Completion;
        _ui.Drain();
        return seen;
    }

    [Fact]
    public async Task Open_NothingActive_StaysIdleWithNoError()
    {
        _box.Approve("021"); // approved but never started: queued, not active (M2-29)
        await using var session = _box.Session(_ui);

        var seen = await RunToEnd(session, s => s.Open());

        Assert.Equal([SessionPhase.Opening, SessionPhase.Idle], seen.Phases);
        Assert.Null(seen.Last!.Error);
        Assert.Null(seen.Last.LastReport);
        Assert.Empty(seen.Delivery);
    }

    [Fact]
    public async Task Start_ApprovedSpec_DeliversEveryTaskWithEventsInOrderOnTheUiThread()
    {
        _box.Approve("021");
        await using var session = _box.Session(_ui);

        var seen = await RunToEnd(session, s => s.Start("021"));

        Assert.Equal(0, seen.OffUiThread);
        Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.Idle], seen.Phases);
        Assert.Equal(Enumerable.Range(1, 3), seen.Statuses.Select(s => s.Version));
        Assert.Equal(RunEnd.Completed, seen.Last!.LastReport!.End);
        Assert.Equal("021", seen.Last.SpecId);
        // The task's life as the board sees it, in the runner's order, between Running and Idle.
        int At<T>(string task) where T : DeliveryEvent => seen.IndexOf(x => x is T e && TaskOf(e) == task);
        var running = seen.IndexOf(x => x is SessionStatus { Phase: SessionPhase.Running });
        Assert.True(running < At<AttemptStarted>("T1"));
        Assert.True(At<AttemptStarted>("T1") < At<ProofEntryStarted>("T1"));
        Assert.True(At<ProofEntryStarted>("T1") < At<ReviewStarted>("T1"));
        Assert.True(At<ReviewStarted>("T1") < At<Integrated>("T1"));
        Assert.True(At<Integrated>("T1") < At<AttemptStarted>("T2"));
        Assert.True(At<Integrated>("T2") < seen.IndexOf(x => x is SpecStatusChanged { Status: SpecStatus.Completed }));
        Assert.True(seen.IndexOf(x => x is SpecStatusChanged { Status: SpecStatus.Completed }) < seen.IndexOf(x => x is SessionStatus { Phase: SessionPhase.Idle }));
        Assert.Contains(seen.Delivery, e => e is SpendAppended);
    }

    [Fact]
    public async Task Events_BeforeTheDrain_WaitInTheQueue()
    {
        _box.Approve("021");
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);

        session.Start("021");
        await session.Completion;

        Assert.Empty(seen.All); // nothing ran on the run's threads
        Assert.True(_ui.Queued > 5);
        _ui.Drain();
        Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
    }

    [Fact]
    public async Task Open_AfterAKillPastTheIntegrationCommit_ReconcilesThenResumes_M2_12()
    {
        _box.Approve("021");
        _box.CrashPoint = p =>
        {
            if (p == IntegrationCrashPoints.AfterRefAdvanced)
                throw new InvalidOperationException("killed after the T1 integration commit");
        };
        await using (var first = _box.Session(_ui))
        {
            await RunToEnd(first, s => s.Start("021"));
            Assert.Equal(SessionCodes.Faulted, first.Status.Error!.Code);
        }
        Assert.Equal(DeliveryTaskStatus.Integrating, _box.State("021").Tasks.Single(t => t.TaskId == "T1").Status);
        _box.CrashPoint = null;

        await using var second = _box.Session(_ui);
        var seen = await RunToEnd(second, s => s.Open());

        Assert.Equal(RunEnd.Completed, seen.Last!.LastReport!.End);
        Assert.Equal("021", seen.Last.SpecId);
        // Git wins (DLV-001): T1 is finished from its commit, never attempted again, before T2 starts.
        Assert.DoesNotContain(seen.Delivery, e => e is AttemptStarted { TaskId: "T1" });
        var t1Done = seen.IndexOf(x => x is TaskPhaseChanged { TaskId: "T1", Status: DeliveryTaskStatus.Done });
        Assert.True(t1Done >= 0);
        Assert.True(t1Done < seen.IndexOf(x => x is AttemptStarted { TaskId: "T2" }));
        Assert.All(_box.State("021").Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
    }

    [Fact]
    public async Task Approval_RequestedThenResolved_FlowsThroughTheUiThread_LTP075()
    {
        _box.Approve("021");
        _box.Override = request =>
        {
            var key = FakeKey.From(request);
            return key is { Role: FakeRole.Executor, TaskId: "T1" } && !key.Calls.Contains("run_command")
                ? SessionSandbox.Call("run_command", new { command = "git status" })
                : null;
        };
        // Ask mode: every command that is not denied asks the human (the app's broker, not a park).
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { Mode = PermissionMode.Ask });
        var seen = new SessionRecorder(session, _ui);

        session.Start("021");
        await _ui.DrainUntil(() => seen.Permissions.OfType<PermissionRequested>().Any(), "the approval request");
        var pending = Assert.Single(session.PendingApprovals);
        var requested = seen.Permissions.OfType<PermissionRequested>().Single().Request;
        Assert.Equal(requested.RequestId, pending.RequestId);
        Assert.Equal("T1", requested.TaskId);
        Assert.Equal(SessionPhase.Running, session.Status.Phase);

        var resolved = session.Resolve(pending, ApprovalDecision.Deny);
        await session.Completion;
        _ui.Drain();

        Assert.Equal(ResolveStatus.Resolved, resolved.Status);
        Assert.Equal(ResolveStatus.NotPending, session.Resolve(pending, ApprovalDecision.Once).Status);
        var answer = seen.Permissions.OfType<PermissionResolved>().Single();
        Assert.Equal((requested.RequestId, ApprovalDecision.Deny), (answer.RequestId, answer.Applied));
        Assert.True(seen.IndexOf(x => x is PermissionRequested) < seen.IndexOf(x => x is PermissionResolved));
        Assert.Empty(session.PendingApprovals);
        Assert.Equal(0, seen.OffUiThread);
        Assert.Equal(RunEnd.Completed, seen.Last!.LastReport!.End); // denied, the executor went on without it
    }

    [Fact]
    public async Task Start_InvalidSpecIdOrWhileARunIsLive_IsACodedResultAndChangesNothing()
    {
        _box.Approve("021");
        await using var session = _box.Session(_ui);
        _box.Gate.Arm();

        Assert.Equal(SessionCodes.NotReady, session.Start("../x").Error.Code);
        session.Start("021");
        await _box.Gate.Entered;
        var busy = session.Status;

        Assert.Equal(SessionCodes.WrongPhase, session.Start("022").Error.Code);
        Assert.Equal(SessionCodes.WrongPhase, session.Open().Error.Code);
        Assert.Equal(busy, session.Status);
        _box.Gate.Open();
        await session.Completion;
        Assert.Equal(RunEnd.Completed, session.Status.LastReport!.End);
    }

    [Fact]
    public async Task Start_SpecNotApproved_StopsWithTheRunnersCodeAndReleasesTheLocks()
    {
        await using var session = _box.Session(_ui);
        await RunToEnd(session, s => s.Open());

        var seen = await RunToEnd(session, s => s.Start("021")); // never approved: no integration branch (DLV-082)

        Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
        Assert.Null(seen.Last.Error);
        Assert.Equal((RunEnd.Stopped, IntegrationCodes.BaseMissing), (seen.Last.LastReport!.End, seen.Last.LastReport.Code));
        Assert.False(_box.AnyLockLive());
    }

    [Fact]
    public async Task Start_ConfigMissing_IsNotReady()
    {
        File.Delete(_box.ConfigPath);
        _box.Approve("021");
        await using var session = _box.Session(_ui);

        var seen = await RunToEnd(session, s => s.Start("021"));

        Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
        Assert.Equal(SessionCodes.NotReady, seen.Last.Error!.Code);
        Assert.Equal([SessionPhase.Opening, SessionPhase.Idle], seen.Phases);
    }

    private static string? TaskOf(DeliveryEvent e) => e switch
    {
        AttemptStarted a => a.TaskId,
        ProofEntryStarted p => p.TaskId,
        ReviewStarted r => r.TaskId,
        Integrated i => i.TaskId,
        _ => null,
    };

    public void Dispose()
    {
        _ui.Dispose();
        _box.Dispose();
    }
}
