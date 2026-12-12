using System.Diagnostics;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-28: the shell's one <see cref="ProjectSession"/> per open project (M3-07), so approving a plan builds it. Nothing spends
/// by itself (owner, Decision Log M3-28): opening the project and a command-line run that ended start nothing; a feature left
/// part-way or approved earlier shows Continue (<see cref="RunView.CanContinue"/>). <see cref="Kick"/> resumes the active
/// feature, else starts the next approved one, and is called only on explicit clicks (Continue, Try again, a limit raised, the
/// switch back to Guided, which restarts the stopped run Guided); Resume does the same; an approved plan starts with
/// <see cref="StartApproved"/>. Never on a file reload, so a waiting or stuck feature never loops. The session
/// runs off the UI thread; its status, delivery and permission events arrive here through the shell's
/// <see cref="IUiDispatcher"/>, in order. With no <see cref="ShellServices.Runs"/> host nothing is hosted and the Board reads
/// the files alone, as for a command-line run. Every member is called on the UI thread.
/// </summary>
public sealed partial class ProjectRuns : IAsyncDisposable
{
    private readonly ShellServices _services;
    private readonly RunCaps _caps;
    private ProjectSession? _session;

    /// <summary>The session's status as the UI thread received it (by version), so every step is drawn in order, never skipped.</summary>
    private SessionStatus? _seen;
    private Task _closing = Task.CompletedTask;
    private Action? _afterClose;
    private LaneView? _lane;
    private ProjectSnapshot? _snapshot;
    private bool _paused;
    private bool _elsewhere;
    private int _generation;
    private bool _disposed;
    private string? _root;

    public ProjectRuns(ShellServices services, RunCaps caps)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _caps = caps ?? throw new ArgumentNullException(nameof(caps));
    }

    /// <summary>Whether this app hosts runs at all (the UI scenes' <c>--runs off</c> and the view-model tests host none).</summary>
    public bool Hosts => _services.Runs is not null;

    /// <summary>The open project's session, once created; null without a host or a project.</summary>
    public ProjectSession? Session => _session;

    /// <summary>What the shell draws over the snapshot.</summary>
    public RunView View { get; private set; } = RunView.None;

    /// <summary>
    /// A live run (or one starting or stopping), or the run of a project just closed still stopping at its safe point: closing
    /// the window asks first (gap1/CloseRunning) and never cuts a step.
    /// </summary>
    public bool IsBusy => _session?.Status.IsBusy == true || IsClosing;

    /// <summary>A closed project's run is still finishing its current step (no session is shown any more).</summary>
    public bool IsClosing => !_closing.IsCompleted;

    /// <summary><see cref="View"/> changed.</summary>
    public event Action? Changed;

    /// <summary>The run moved: the Board rereads now rather than after the file watcher's quiet period.</summary>
    public event Action? ReloadWanted;

    /// <summary>A delivery event of the hosted run (the 80% notice reads <c>spend_limit_80</c> from it).</summary>
    public event Action<DeliveryEvent>? Delivery;

    /// <summary>
    /// The project opened: its session is created off the UI thread (it reads the pause file; the catalog is primed from disk),
    /// the catalog is refreshed in the background when stale (M3-27; a failed fetch keeps the copy). Nothing starts (owner,
    /// M3-28): what can go on shows Continue.
    /// A session of the previous project is closed first (awaited, so its locks are free before the new one opens).
    /// </summary>
    public async Task OpenAsync(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (_disposed)
            return;
        var generation = ++_generation;
        await CloseSessionAsync().ConfigureAwait(true);
        if (_services.Runs is not { } host || generation != _generation || _disposed)
            return;
        var catalog = _services.Settings.Catalog;
        var options = new ProjectSessionOptions
        {
            Host = host,
            Dispatcher = _services.Dispatcher,
            ConfigPath = _services.Settings.ConfigPath,
            Catalog = catalog.Prime, // M3-27: the app's live catalog (the local copy, else the snapshot, until a fetch lands)
            Settings = _services.AskForIdentity ? spec => _caps.Settings(spec) with { AskForIdentity = true, IdentityGit = _services.Processes } : _caps.Settings,
        };
        var session = await Task.Run(() =>
        {
            catalog.Prime();
            return _services.Sessions(root, options);
        }).ConfigureAwait(true);
        // Review F-01: the project was closed (or another opened, or the window closed) while the session was created: it
        // never runs.
        if (generation != _generation || _disposed)
        {
            await session.DisposeAsync().ConfigureAwait(true);
            return;
        }
        _root = root;
        _session = session;
        _asked.Clear(); // M3-10: stamps belong to the session that asked
        _seen = session.Status;
        session.StatusChanged += status => OnStatus(session, status);
        session.DeliveryRaised += e => OnDelivery(session, e);
        session.PermissionRaised += e => OnPermission(session, e);
        _ = RefreshCatalogAsync(catalog);
        Refresh();
    }

    /// <summary>
    /// A plan was approved in the app: with no active feature, the next approved one starts at once (the queue goes on after
    /// it); an active feature left part-way is not resumed by it, it keeps its Continue (Decision Log, M3-28).
    /// </summary>
    public void StartApproved()
    {
        if (_session is not { } session || session.Status.Phase is not (SessionPhase.NotOpened or SessionPhase.Idle)
            || _paused || session.Status.Paused || _elsewhere)
            return;
        Started(session.StartApproved());
    }

    /// <summary>
    /// Starts what can run now: the active feature (resumed after the reconciler, M2-12), else the next approved one. Nothing
    /// while a run is live here, while the project is paused or while another process holds the run.
    /// </summary>
    public void Kick()
    {
        if (_session is not { } session || session.Status.Phase is not (SessionPhase.NotOpened or SessionPhase.Idle)
            || _paused || session.Status.Paused || _elsewhere)
            return;
        Started(session.StartNext());
    }

    private void Started(Result<SessionStatus, SessionError> started)
    {
        // A refusal is the status it raises (lock held, nothing ready): drawn, never thrown.
        if (started.TryGetValue(out var status))
        {
            See(status);
            if (status.Phase == SessionPhase.Opening)
                _ = RefreshCatalogAsync(_services.Settings.Catalog); // M3-27 "before a run": a stale copy is refreshed; the run never waits for it
        }
        Refresh();
    }

    /// <summary>The snapshot the Board just drew: pause, the lane and whether the command line holds the run.</summary>
    public void OnSnapshot(ProjectSnapshot? snapshot)
    {
        _snapshot = snapshot;
        _lane = snapshot?.Active;
        _paused = snapshot?.Paused == true;
        // A command-line run that ended starts nothing here (owner, M3-28): what can go on shows Continue.
        _elsewhere = _lane is { RunElsewhere: true };
        Refresh();
    }

    /// <summary>The one Pause, for a run hosted here: saved in the project's state, the run stops at its next safe point.</summary>
    public Result<SessionStatus, SessionError>? Pause() => _session?.Pause();

    /// <summary>Resume: the pause is lifted, the active feature resumes, else the next approved one starts.</summary>
    public Result<SessionStatus, SessionError>? Resume()
    {
        if (_session is not { } session)
            return null;
        _paused = false;
        var resumed = session.Resume(startQueue: !_elsewhere);
        Refresh();
        return resumed;
    }

    /// <summary>
    /// The window or the project is closing. With nothing live the session closes at once and <paramref name="then"/> runs;
    /// with a live run the caller shows the close dialog (true is returned) and <paramref name="then"/> runs once the run has
    /// stopped at its safe point after <see cref="ConfirmClose"/>.
    /// </summary>
    public bool RequestClose(Action then)
    {
        ArgumentNullException.ThrowIfNull(then);
        if (_session is not { } session || !session.Status.IsBusy)
        {
            if (IsClosing)
            {
                // The project was closed while its run was live: the close follows once that run has stopped (on the UI thread).
                _ = _closing.ContinueWith(_ => _services.Dispatcher.Post(then), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default);
                return true;
            }
            then();
            return false;
        }
        _afterClose = then;
        session.RequestClose();
        return true;
    }

    /// <summary>"Close when safe": the run is cancelled and stops at its next safe point; the close follows.</summary>
    public void ConfirmClose() => _session?.ConfirmClose();

    /// <summary>"Keep working": the run never stopped.</summary>
    public void KeepRunning()
    {
        _afterClose = null;
        _session?.KeepRunning();
    }

    /// <summary>
    /// Closes the open project's session (cancelling a live run and waiting for its safe point) and forgets it. A session still
    /// being created for it is discarded when it arrives (review F-01).
    /// </summary>
    public Task CloseCurrentAsync()
    {
        _generation++;
        return CloseSessionAsync();
    }

    private Task CloseSessionAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            _asked.Clear();
            _afterClose = null;
            _lane = null;
            _snapshot = null;
            _seen = null;
            _root = null;
            _elsewhere = false;
            _asked.Clear();
            View = RunView.None;
            Changed?.Invoke();
            _closing = session.DisposeAsync().AsTask();
        }
        return _closing;
    }

    private void OnStatus(ProjectSession session, SessionStatus status)
    {
        if (!ReferenceEquals(session, _session))
            return;
        See(status);
        Refresh();
        if (status.Phase is SessionPhase.Idle or SessionPhase.Closed or SessionPhase.Running)
            ReloadWanted?.Invoke();
        if (status.Phase == SessionPhase.Closed)
        {
            if (_afterClose is { } then)
            {
                _afterClose = null;
                then();
            }
            else if (!_disposed && _root is { } root)
            {
                // Review note 3: the run ended by itself while the close was asked, and the close did not go through ("Keep
                // working" came after the end): the project stays open, so it gets a fresh session (it starts nothing).
                _ = ReopenAsync(root);
            }
            return;
        }
        // Review F-03 of M3-24: switching back to Guided stopped the Autonomous run at a safe point; the next run starts Guided.
        if (status.Phase == SessionPhase.Idle && status.LastReport?.Code == AutonomyCodes.Withdrawn)
            Kick();
    }

    private void OnDelivery(ProjectSession session, DeliveryEvent e)
    {
        if (!ReferenceEquals(session, _session))
            return;
        Delivery?.Invoke(e);
        if (e is not (SessionStarted or SessionStep)) // M3-22j: who is working changes no file; no reread per tool call
            ReloadWanted?.Invoke();
    }

    private void See(SessionStatus status)
    {
        if (_seen is null || status.Version >= _seen.Version)
            _seen = status;
    }

    private void Refresh()
    {
        var next = RunView.For(_session is null ? null : _seen, _session?.PendingApprovals.Count ?? 0, _lane);
        if (next.Activity == RunActivity.None && _session is { } session && _seen?.Phase is SessionPhase.NotOpened or SessionPhase.Idle
            && !_paused && !session.Status.Paused && !_elsewhere && RunView.ReadyToContinue(_snapshot))
            next = next with { CanContinue = true };
        if (next == View)
            return;
        View = next;
        Changed?.Invoke();
    }

    private async Task ReopenAsync(string root)
    {
        try
        {
            await OpenAsync(root).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No session: the Board reads the files alone, as for a command-line run; traced, never unobserved.
            Trace.TraceError($"session not reopened: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static async Task RefreshCatalogAsync(Settings.AppCatalog catalog)
    {
        try
        {
            await catalog.EnsureFreshAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Advisory, any failure (review note 7: no unobserved task exception): the run uses the copy in force (M3-27:
            // offline never blocks a run); traced, not swallowed silently.
            Trace.TraceWarning($"catalog refresh failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The window closed: nothing opens or starts afterwards (review F-01), and a live run stops at its safe point.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await CloseCurrentAsync().ConfigureAwait(false);
    }
}
