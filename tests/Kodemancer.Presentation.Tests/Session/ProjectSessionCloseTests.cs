using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// M3-07: closing cancels the run at its next safe point and the next open recovers through the reconciler (M2-12); an
/// exception is a coded error state, logged; dispose leaves no task running; a refusing UI thread or a throwing subscriber
/// is logged and never breaks the run.
/// </summary>
public sealed class ProjectSessionCloseTests : IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    /// <summary>Starts 021 and returns once its first model call is held by the gate (Running, both locks held).</summary>
    private async Task<(ProjectSession Session, SessionRecorder Seen)> Held()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);
        session.Start("021");
        await _box.Gate.Entered;
        await _ui.DrainUntil(() => seen.Reached(SessionPhase.Running), "Running");
        return (session, seen);
    }

    [Fact]
    public async Task RequestClose_WhileRunning_AsksThenKeepRunningGoesBack()
    {
        var (session, seen) = await Held();
        await using (session)
        {
            Assert.Equal(SessionPhase.CloseRequested, session.RequestClose().Phase);
            Assert.True(session.Status.IsBusy);
            Assert.Equal(SessionPhase.Running, session.KeepRunning().Phase);
            Assert.Equal(SessionPhase.Running, session.ConfirmClose().Phase); // nothing to confirm any more
            _box.Gate.Open();
            await session.Completion;
            _ui.Drain();

            Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.CloseRequested, SessionPhase.Running, SessionPhase.Idle], seen.Phases);
            Assert.Equal(RunEnd.Completed, seen.Last!.LastReport!.End);
        }
    }

    [Fact]
    public async Task ConfirmClose_WhileRunning_CancelsAtASafePointThenTheNextOpenRecovers_M2_12()
    {
        var (session, seen) = await Held();
        await using (session)
        {
            session.RequestClose();
            Assert.Equal(SessionPhase.Cancelling, session.ConfirmClose().Phase);
            await session.Completion; // the held model call is cancelled: no Open() of the gate
            _ui.Drain();
            var queuedAfterClose = _ui.Queued;

            Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.CloseRequested, SessionPhase.Cancelling, SessionPhase.Closed],
                seen.Phases);
            Assert.Null(seen.Last!.Error);
            // The runner saw the cancellation at its safe point and said so (not an exception, not a fault).
            Assert.Equal((RunEnd.Cancelled, RunnerCodes.Cancelled), (seen.Last.LastReport?.End, seen.Last.LastReport?.Code));
            Assert.IsType<SessionStatus>(seen.All[^1]); // Closed is the last thing raised
            Assert.Equal(0, queuedAfterClose);
            Assert.False(_box.AnyLockLive());
            Assert.Equal(SessionCodes.WrongPhase, session.Start("021").Error.Code);
        }
        Assert.NotEqual(DeliveryTaskStatus.Done, _box.State("021").Tasks.Single(t => t.TaskId == "T1").Status);

        await using var reopened = _box.Session(_ui);
        var again = new SessionRecorder(reopened, _ui);
        reopened.Open(); // 021 is active (started), so open resumes it
        await reopened.Completion;
        _ui.Drain();

        Assert.Equal(RunEnd.Completed, again.Last!.LastReport!.End);
        Assert.Equal("021", again.Last.SpecId);
        Assert.All(_box.State("021").Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
    }

    [Fact]
    public async Task RequestClose_RunEndsBeforeTheAnswer_Closes()
    {
        var (session, seen) = await Held();
        await using (session)
        {
            session.RequestClose();
            _box.Gate.Open();
            await session.Completion;
            _ui.Drain();

            Assert.Equal(SessionPhase.Closed, session.Status.Phase);
            Assert.Equal(RunEnd.Completed, seen.Last!.LastReport!.End);
            Assert.Equal(SessionPhase.Closed, session.ConfirmClose().Phase);
            Assert.Equal(SessionPhase.Closed, session.KeepRunning().Phase);
        }
    }

    [Fact]
    public async Task RequestClose_NothingLive_ClosesAtOnce()
    {
        await using var fresh = _box.Session(_ui);
        Assert.Equal(SessionPhase.Closed, fresh.RequestClose().Phase);

        await using var idle = _box.Session(_ui);
        idle.Open();
        await idle.Completion;
        Assert.Equal(SessionPhase.Closed, idle.RequestClose().Phase);
        Assert.Equal(SessionCodes.WrongPhase, idle.Open().Error.Code);
    }

    [Fact]
    public async Task RunnerThrows_IsAFaultedErrorStateLoggedAndTheNextOpenRecovers()
    {
        _box.Approve("021");
        var thrown = 0;
        _box.CrashPoint = p =>
        {
            if (p == RunnerCrashPoints.AfterAttemptStarted && Interlocked.Increment(ref thrown) == 1)
                throw new InvalidOperationException("runner bug with sk-" + "ant-" + new string('z', 24));
        };
        await using (var session = _box.Session(_ui))
        {
            var seen = new SessionRecorder(session, _ui);
            session.Start("021");
            await session.Completion;
            _ui.Drain();

            Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
            Assert.Equal(SessionCodes.Faulted, seen.Last.Error!.Code);
            Assert.StartsWith("InvalidOperationException: runner bug", seen.Last.Error.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("zzzzzzzz", seen.Last.Error.Detail, StringComparison.Ordinal); // redacted
            Assert.Null(seen.Last.LastReport);
            Assert.False(_box.AnyLockLive());
            var text = _box.SessionLogText();
            Assert.Contains("\"code\":\"session_faulted\"", text, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
            Assert.DoesNotContain("zzzzzzzz", text, StringComparison.Ordinal);
        }

        await using var reopened = _box.Session(_ui);
        reopened.Open();
        await reopened.Completion;

        Assert.Null(reopened.Status.Error);
        Assert.Equal(RunEnd.Completed, reopened.Status.LastReport!.End);
    }

    [Fact]
    public async Task DisposeAsync_WhileRunning_StopsTheRunAndLeavesNoTask()
    {
        var (session, _) = await Held();

        await session.DisposeAsync();
        await session.DisposeAsync(); // idempotent

        Assert.True(session.Completion.IsCompletedSuccessfully);
        Assert.Equal(SessionPhase.Closed, session.Status.Phase);
        Assert.Empty(session.PendingApprovals);
        Assert.False(_box.AnyLockLive());
        Assert.Equal(SessionCodes.WrongPhase, session.Start("021").Error.Code);
    }

    [Fact]
    public async Task ConfirmClose_WhileAnApprovalWaits_DeniesItThenCloses_LTP076()
    {
        _box.Approve("021");
        _box.Override = request =>
        {
            var key = FakeKey.From(request);
            return key is { Role: FakeRole.Executor, TaskId: "T1" } && !key.Calls.Contains("run_command")
                ? SessionSandbox.Call("run_command", new { command = "git status" })
                : null;
        };
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { Mode = PermissionMode.Ask });
        var seen = new SessionRecorder(session, _ui);
        session.Start("021");
        await _ui.DrainUntil(() => seen.Permissions.OfType<PermissionRequested>().Any(), "the approval request");
        Assert.Single(session.PendingApprovals);

        session.RequestClose();
        session.ConfirmClose();
        await session.Completion;
        _ui.Drain();

        var requested = seen.Permissions.OfType<PermissionRequested>().Single().Request;
        var resolved = seen.Permissions.OfType<PermissionResolved>().Single();
        Assert.Equal((requested.RequestId, ApprovalDecision.Deny), (resolved.RequestId, resolved.Applied));
        Assert.True(seen.IndexOf(x => x is PermissionResolved) < seen.IndexOf(x => x is SessionStatus { Phase: SessionPhase.Closed }));
        Assert.Equal(SessionPhase.Closed, seen.Last!.Phase);
        Assert.Empty(session.PendingApprovals);
        Assert.False(_box.AnyLockLive());
    }

    /// <summary>
    /// The wind-down a confirmed close sets off (the pending approval denied, the executor's and the runner's ends, the
    /// Closed status) never runs on the thread that confirmed: that is the UI thread, which must stay free. ConfirmClose
    /// runs on a dedicated thread with no synchronization context (as an inline continuation would find it), kept alive
    /// until the end so its id cannot be reused.
    /// </summary>
    [Fact]
    public async Task ConfirmClose_WhileAnApprovalWaits_WindsDownOffTheCallersThread()
    {
        _box.Approve("021");
        _box.Override = request =>
        {
            var key = FakeKey.From(request);
            return key is { Role: FakeRole.Executor, TaskId: "T1" } && !key.Calls.Contains("run_command")
                ? SessionSandbox.Call("run_command", new { command = "git status" })
                : null;
        };
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { Mode = PermissionMode.Ask });
        var seen = new SessionRecorder(session, _ui);
        int? resolvedOn = null, closedOn = null;
        session.PermissionRaised += e => resolvedOn = e is PermissionResolved ? _ui.PostedFrom : resolvedOn;
        session.StatusChanged += s => closedOn = s.Phase == SessionPhase.Closed ? _ui.PostedFrom : closedOn;
        session.Start("021");
        await _ui.DrainUntil(() => seen.Permissions.OfType<PermissionRequested>().Any(), "the approval request");
        session.RequestClose();

        using var release = new ManualResetEventSlim();
        var confirmed = new TaskCompletionSource<SessionPhase>(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = new Thread(() =>
        {
            confirmed.SetResult(session.ConfirmClose().Phase);
            release.Wait();
        }) { IsBackground = true };
        caller.Start();
        try
        {
            Assert.Equal(SessionPhase.Cancelling, await confirmed.Task);
            await session.Completion;
            _ui.Drain();
        }
        finally
        {
            release.Set();
            caller.Join();
        }

        Assert.Equal(ApprovalDecision.Deny, seen.Permissions.OfType<PermissionResolved>().Single().Applied);
        Assert.Equal(SessionPhase.Closed, seen.Last!.Phase);
        Assert.NotNull(resolvedOn);
        Assert.NotNull(closedOn);
        Assert.NotEqual(caller.ManagedThreadId, resolvedOn);
        Assert.NotEqual(caller.ManagedThreadId, closedOn);
    }

    [Fact]
    public async Task Subscriber_Throws_IsLoggedAndLaterNotificationsStillArrive()
    {
        await using var session = _box.Session(_ui);
        var phases = new List<SessionPhase>();
        session.StatusChanged += s =>
        {
            phases.Add(s.Phase);
            if (s.Phase == SessionPhase.Opening)
                throw new InvalidOperationException("a broken view");
        };

        session.Open();
        await session.Completion;
        _ui.Drain();

        Assert.Equal([SessionPhase.Opening, SessionPhase.Idle], phases);
        Assert.Contains(SessionCodes.ListenerFailed, _box.SessionLogText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatcher_Refuses_IsLoggedAndTheRunStillEnds()
    {
        _box.Approve("021");
        _ui.Refuse = true;
        await using var session = _box.Session(_ui);
        var events = new List<DeliveryEvent>();
        session.DeliveryRaised += events.Add;

        session.Start("021");
        await session.Completion;

        Assert.Equal(RunEnd.Completed, session.Status.LastReport!.End);
        Assert.Empty(events);
        Assert.Contains(SessionCodes.DispatchFailed, _box.SessionLogText(), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _ui.Dispose();
        _box.Dispose();
    }
}
