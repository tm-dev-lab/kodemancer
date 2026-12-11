using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Session;

/// <summary>
/// M3-07: the in-process delivery host of one open project (Decision Log, 2026-12-10: the runner runs in the app). It owns
/// at most one <see cref="Core.Delivery.Runner.DeliveryRunner"/> at a time, composed by Hosting exactly as the CLI's
/// <c>deliver</c>, on a background task. <see cref="Open"/> resumes the project's active spec (M2-29): the runner reconciles
/// Git and the state first (M2-12), then resumes. The project lock of M2-29 is the runner's, so an app and a CLI on one
/// project exclude each other: the second is refused with Core's code and <see cref="SessionError.ActiveSpecId"/>. Every
/// delivery event, permission event and status change reaches the app through <see cref="IUiDispatcher"/>, in order.
/// Closing cancels the run at its next safe point; an exception becomes <see cref="SessionCodes.Faulted"/> and is logged.
/// Results, never exceptions, for every call.
/// </summary>
public sealed partial class ProjectSession : IAsyncDisposable
{
    private readonly ProjectSessionOptions _options;
    private readonly DeliveryPaths _paths;
    private readonly SessionRelay _relay;
    private readonly ApprovalBroker _broker;
    private readonly PermissionTap _permissions;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _approvalProjects = new(StringComparer.Ordinal);
    private SessionStatus _status = new(SessionPhase.NotOpened, null, null, null, 0);
    private SessionPhase _beforeClose;
    private CancellationTokenSource? _cts;
    private Task? _cancelled;
    private Task _completion = Task.CompletedTask;
    private bool _disposed;

    public ProjectSession(string repoRoot, ProjectSessionOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        ArgumentNullException.ThrowIfNull(options);
        Root = Path.GetFullPath(repoRoot);
        _options = options;
        _paths = new DeliveryPaths(Root);
        _relay = new SessionRelay(options.Dispatcher, e => DeliveryRaised?.Invoke(e), e => PermissionRaised?.Invoke(e), (code, ex) => Log(code, ex, null));
        _permissions = new PermissionTap(this);
        // "Always" is saved in the project's command settings (LTP-079), the store the executors read.
        _broker = new ApprovalBroker(project => ProjectPolicy.StoreFor(options.Host, project), _permissions);
        _status = _status with { Paused = ProjectPause.IsPaused(_paths) };
    }

    /// <summary>The project folder (the repository's working folder).</summary>
    public string Root { get; }

    public SessionStatus Status
    {
        get
        {
            lock (_gate)
                return _status;
        }
    }

    /// <summary>The live background task (completed when none); it never faults, its outcome is in <see cref="Status"/>.</summary>
    public Task Completion
    {
        get
        {
            lock (_gate)
                return _completion;
        }
    }

    /// <summary>Every status change, on the UI thread.</summary>
    public event Action<SessionStatus>? StatusChanged;

    /// <summary>M3-03's delivery events, on the UI thread, in the order the runner raised them.</summary>
    public event Action<DeliveryEvent>? DeliveryRaised;

    /// <summary>The executors' permission events (requested, resolved...), on the UI thread (M3-10 draws the panel).</summary>
    public event Action<PermissionEvent>? PermissionRaised;

    /// <summary>Opens the project: resumes its active spec in the background, or stays <see cref="SessionPhase.Idle"/> when none is active.</summary>
    public Result<SessionStatus, SessionError> Open() => Launch(null, false, SessionPhase.NotOpened);

    /// <summary>
    /// M3-28: the app's start on an explicit click (Continue, Try again, a raised limit; Resume does the same): resumes the project's active feature,
    /// else starts the next approved one in queue order (M3-08, the cap rule of <see cref="NextQueued"/>), from a session not
    /// opened yet or idle. Nothing starts while the project is paused; a run another process holds is refused (M2-29).
    /// </summary>
    public Result<SessionStatus, SessionError> StartNext() => Launch(null, true, SessionPhase.NotOpened, SessionPhase.Idle);

    /// <summary>
    /// M3-28 (owner, Decision Log): a plan approved in the app. With no active feature, the next approved one starts in queue
    /// order (the queue goes on after it, as for <see cref="StartNext"/>); an active feature is never resumed by it (it waits
    /// for Continue), and then nothing starts: the session ends idle, quietly.
    /// </summary>
    public Result<SessionStatus, SessionError> StartApproved() => Launch(null, true, SessionPhase.NotOpened, SessionPhase.Idle, resumeActive: false);

    /// <summary>
    /// Delivers <paramref name="specId"/> (an approved spec: the app's choice, M3-08's queue) from a session not opened yet
    /// or idle; the runner refuses it while another feature is active (M2-29) and resumes it when it is the active one.
    /// </summary>
    public Result<SessionStatus, SessionError> Start(string specId)
    {
        if (!DeliveryIds.IsValid(specId))
            return new SessionError(SessionCodes.NotReady, $"'{specId}' is not a valid spec id");
        return Launch(specId, false, SessionPhase.NotOpened, SessionPhase.Idle);
    }

    /// <summary>
    /// The window wants to close. With nothing live the session closes at once; with work live it moves to
    /// <see cref="SessionPhase.CloseRequested"/> and waits for <see cref="ConfirmClose"/> or <see cref="KeepRunning"/>.
    /// </summary>
    public SessionStatus RequestClose()
    {
        lock (_gate)
        {
            switch (_status.Phase)
            {
                case SessionPhase.NotOpened or SessionPhase.Idle:
                    Set(_status with { Phase = SessionPhase.Closed });
                    break;
                case SessionPhase.Opening or SessionPhase.Running:
                    _beforeClose = _status.Phase;
                    Set(_status with { Phase = SessionPhase.CloseRequested });
                    break;
            }
            return _status;
        }
    }

    /// <summary>Close confirmed: cancels the run, which stops at its next safe point; <see cref="SessionPhase.Closed"/> follows when it has.</summary>
    public SessionStatus ConfirmClose()
    {
        lock (_gate)
        {
            if (_status.Phase == SessionPhase.CloseRequested)
            {
                Set(_status with { Phase = SessionPhase.Cancelling });
                CancelRun();
            }
            return _status;
        }
    }

    /// <summary>Close declined: back to where the session was; the run never stopped.</summary>
    public SessionStatus KeepRunning()
    {
        lock (_gate)
        {
            if (_status.Phase == SessionPhase.CloseRequested)
                Set(_status with { Phase = _beforeClose });
            return _status;
        }
    }

    /// <summary>Closes without asking (app exit): cancels any live run and waits for it to stop at its safe point.</summary>
    public async Task<SessionStatus> CloseAsync()
    {
        Task done, cancelled;
        lock (_gate)
        {
            if (_status.Phase is SessionPhase.NotOpened or SessionPhase.Idle)
                Set(_status with { Phase = SessionPhase.Closed });
            else if (_status.Phase != SessionPhase.Closed)
            {
                Set(_status with { Phase = SessionPhase.Cancelling });
                CancelRun();
            }
            done = _completion;
            cancelled = _cancelled ?? Task.CompletedTask;
        }
        await done.ConfigureAwait(false);
        await cancelled.ConfigureAwait(false); // never faults; the source is disposed only after its callbacks ran
        return Status;
    }

    /// <summary>
    /// M3-24 (9): the one Pause for everything. Saved in the project's state (<see cref="ProjectPause"/>), so the CLI and a
    /// reopened app see it too; a live run stops at its next safe point (an integration is never cut, DLV-068) and the session
    /// ends Idle with <see cref="SessionStatus.Paused"/>; nothing starts and the queue does not move until <see cref="Resume"/>.
    /// </summary>
    public Result<SessionStatus, SessionError> Pause()
    {
        if (ProjectPause.Pause(_paths, DateTimeOffset.UtcNow) is { } notSaved)
            return new SessionError(notSaved.Code, notSaved.Detail);
        lock (_gate)
        {
            if (_disposed || _status.Phase == SessionPhase.Closed)
                return _status;
            Set(_status with { Paused = true });
            if (_status.IsBusy)
                CancelRun();
            return _status;
        }
    }

    /// <summary>
    /// M3-24 (9): lifts the pause and, from a session not opened or idle, resumes the project's active feature (as <see cref="Open"/>);
    /// with <paramref name="startQueue"/> (M3-28, the app), the next approved feature when none is active (as <see cref="StartNext"/>).
    /// </summary>
    public Result<SessionStatus, SessionError> Resume(bool startQueue = false)
    {
        if (ProjectPause.Resume(_paths) is { } notLifted)
            return new SessionError(notLifted.Code, notLifted.Detail);
        lock (_gate)
        {
            if (_disposed || _status.Phase == SessionPhase.Closed)
                return _status;
            Set(_status with { Paused = false });
            if (_status.Phase is not (SessionPhase.NotOpened or SessionPhase.Idle))
                return _status;
        }
        return Launch(null, startQueue, SessionPhase.NotOpened, SessionPhase.Idle);
    }

    /// <summary>The command approvals waiting for the human now (redacted, LTP-077).</summary>
    public IReadOnlyList<PendingApproval> PendingApprovals
    {
        get
        {
            string[] projects;
            lock (_gate)
                projects = [.. _approvalProjects];
            return [.. projects.SelectMany(_broker.Pending)];
        }
    }

    /// <summary>Answers a pending approval (LTP-075); the run waiting on it goes on. A stale request is <see cref="ResolveStatus.NotPending"/>.</summary>
    public ResolveResult Resolve(PendingApproval request, ApprovalDecision decision)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _broker.Resolve(request.ProjectId, request.RequestId, decision);
    }

    /// <summary>Closes (cancelling a live run and waiting for it), then releases the session's resources. Idempotent.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        await CloseAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _cts?.Dispose();
            _cts = null;
        }
        DisposeLog();
    }

    private Result<SessionStatus, SessionError> Launch(string? specId, bool queue, params SessionPhase[] from) =>
        Launch(specId, queue, from[0], from.Length > 1 ? from[1] : from[0], resumeActive: true);

    private Result<SessionStatus, SessionError> Launch(string? specId, bool queue, SessionPhase from, SessionPhase orFrom, bool resumeActive)
    {
        lock (_gate)
        {
            if (_disposed || (_status.Phase != from && _status.Phase != orFrom))
                return new SessionError(SessionCodes.WrongPhase, $"the session is {_status.Phase}; this needs {from} or {orFrom}");
            _cts?.Dispose(); // the previous run has ended: the phase is Idle only after its last step (and no close cancelled it)
            var cts = new CancellationTokenSource();
            _cts = cts;
            _cancelled = null;
            Set(_status with { Phase = SessionPhase.Opening, SpecId = specId ?? _status.SpecId, Error = null });
            _completion = Task.Run(() => BodyAsync(specId, queue, resumeActive, cts.Token));
            return _status;
        }
    }

    /// <summary>Moves Opening to Running once the run is composed; false when close was confirmed meanwhile (nothing starts).</summary>
    private bool EnterRunning(string specId)
    {
        lock (_gate)
        {
            switch (_status.Phase)
            {
                case SessionPhase.Opening:
                    Set(_status with { Phase = SessionPhase.Running, SpecId = specId });
                    return true;
                case SessionPhase.CloseRequested:
                    _beforeClose = SessionPhase.Running;
                    Set(_status with { SpecId = specId });
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>M3-08: the queue starts <paramref name="next"/> on the same background task; false when a close is pending (nothing starts).</summary>
    private bool Continue(string next)
    {
        lock (_gate)
        {
            if (_status.Phase != SessionPhase.Running || _status.Paused || ProjectPause.IsPaused(_paths))
                return false;
            Set(_status with { Phase = SessionPhase.Opening, SpecId = next });
            return true;
        }
    }

    /// <summary>The run is over: Closed when the window asked to close (the dialog has nothing left to wait for), else Idle.</summary>
    private void End(string? specId, RunReport? report, SessionError? error)
    {
        lock (_gate)
        {
            var closing = _status.Phase is SessionPhase.CloseRequested or SessionPhase.Cancelling;
            Set(_status with { Phase = closing ? SessionPhase.Closed : SessionPhase.Idle, SpecId = specId ?? _status.SpecId, LastReport = report, Error = error });
        }
    }

    /// <summary>
    /// Under <see cref="_gate"/>, once per run: cancels it on the thread pool. <see cref="CancellationTokenSource.Cancel()"/>
    /// runs the token's callbacks inline, and the continuations they complete (the pending approval's denial, the
    /// executor's and the runner's wind-down: Git, state writes) would run on the caller's thread, the UI thread. The task
    /// never faults (a callback's exception is logged) and the source is not disposed before it has run.
    /// </summary>
    private void CancelRun()
    {
        if (_cts is not { } cts || _cancelled is not null)
            return;
        _cancelled = Task.Run(() =>
        {
            try
            {
                cts.Cancel();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log(SessionCodes.Faulted, ex, null);
            }
        });
    }

    /// <summary>Under <see cref="_gate"/>: the new status, raised on the UI thread; Closed is the last thing raised.</summary>
    private void Set(SessionStatus next)
    {
        _status = next with { Version = _status.Version + 1 };
        var raised = _status;
        if (raised.Phase == SessionPhase.Closed)
            _relay.Seal(() => StatusChanged?.Invoke(raised));
        else
            _relay.Post(() => StatusChanged?.Invoke(raised));
    }

    /// <summary>Remembers which project ids asked (the broker lists pending requests per project), then relays the event.</summary>
    private sealed class PermissionTap(ProjectSession session) : IPermissionEventSink
    {
        public void Publish(PermissionEvent permissionEvent)
        {
            if (permissionEvent is PermissionRequested requested)
                lock (session._gate)
                    session._approvalProjects.Add(requested.ProjectId);
            session._relay.Publish(permissionEvent);
        }
    }
}
