using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-28: the run the shell hosts (<see cref="ProjectRuns"/>). Approving a plan, the Board's Continue, Resume, a raised limit and
/// the Board's Try again start what can run; opening the project and a command-line run that ended never do (owner rule); the title bar chip, the Pause, Needs you and the
/// Board follow the session's live state; closing the window or the project while a run is live asks first
/// (<see cref="CloseRunning"/>) and stops at a safe point.
/// </summary>
public sealed partial class ShellViewModel
{
    private ProjectRuns _runs = null!;
    private int _reloadQueued;

    /// <summary>The run cap from one source (M3-24 follow-up c): the Board's snapshot and the hosted session read it.</summary>
    public RunCaps Caps { get; private set; } = null!;

    /// <summary>The run the open project hosts (null session when none is hosted).</summary>
    public ProjectRuns Runs => _runs;

    /// <summary>The close-while-running dialog (gap1/CloseRunning).</summary>
    public CloseRunningViewModel CloseRunning { get; private set; } = null!;

    /// <summary>The harness's word for the hosted run (scene report). Not shown.</summary>
    [ObservableProperty]
    public partial string RunWord { get; private set; } = string.Empty;

    /// <summary>Raised when the window may close now (the run stopped at its safe point after "Close when safe").</summary>
    public event Action? WindowCanClose;

    private void SetUpRuns()
    {
        Caps = new RunCaps(_options.SpendCapUsd, root => SettingsCap(root)());
        _runs = new ProjectRuns(_services, Caps);
        CloseRunning = new CloseRunningViewModel(() => _runs.KeepRunning(), () => _runs.ConfirmClose());
        CloseRunning.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CloseRunningViewModel.IsOpen) or nameof(CloseRunningViewModel.IsFinishing))
            {
                OnPropertyChanged(nameof(IsModalOpen));
                OnPropertyChanged(nameof(SceneState));
            }
        };
        _runs.Changed += () =>
        {
            RunWord = _runs.View.Word;
            if (CloseRunning.IsOpen)
                CloseRunning.SetRefusesApproval(_runs.View.Approvals > 0);
            if (Project is { } project)
                Show(project);
        };
        _runs.ReloadWanted += ReloadSoon;
        _runs.Delivery += Board.OnDelivery;
        _runs.Delivery += OnSpendEvent; // M3-09: a hosted model call reads the spend log at once
        Board.Raise.Raised += () => StartWithIdentity(_runs.Kick); // M3-38: every start asks for the name and email first; a raised limit can let a stopped feature go on (M3-24 "goes on next")
        Board.TryAgain = () => StartWithIdentity(_runs.Kick);
        Board.ContinueRun = () => StartWithIdentity(_runs.Kick); // owner (M3-28): opening a project never starts spending; Continue is the click
        Conversation.Approved = _ => StartWithIdentity(_runs.StartApproved); // "You approve the plan, then it runs." (Decision Log, M3-28)
    }

    /// <summary>
    /// The window's close button. True: close now (nothing runs). False: the close dialog is shown; <see cref="WindowCanClose"/>
    /// follows once the run has stopped at its safe point, or nothing happens after "Keep working".
    /// </summary>
    public bool RequestWindowClose()
    {
        if (!_runs.IsBusy)
            return true;
        if (!CloseRunning.IsOpen)
            AskToClose(() => WindowCanClose?.Invoke());
        return false;
    }

    /// <summary>Opening another folder while a run is live asks first, then opens it once the run has stopped.</summary>
    private bool AskBeforeLeaving(Action then)
    {
        if (!_runs.IsBusy)
            return false;
        if (!CloseRunning.IsOpen)
            AskToClose(then);
        return true;
    }

    private void AskToClose(Action then)
    {
        Board.CloseDialogs();
        CloseRunning.Open(Project?.Snapshot?.Active?.Title, _runs.View.Approvals > 0, finishing: _runs.Session is null && _runs.IsClosing);
        _runs.RequestClose(() =>
        {
            CloseRunning.Done();
            then();
        });
    }

    /// <summary>The hosted run moved: one reload of the Board off the UI thread, coalesced (the snapshot stays the one projection).</summary>
    private void ReloadSoon()
    {
        if (_feed is not { } feed || Interlocked.Exchange(ref _reloadQueued, 1) == 1)
            return;
        _ = Task.Run(() =>
        {
            Interlocked.Exchange(ref _reloadQueued, 0);
            feed.Reload();
        });
    }

    /// <summary>The snapshot with the hosted run laid over it (the chip, the Pause, Needs you and the Board read it).</summary>
    private ProjectView? WithRun(ProjectView? project) => project is null ? null : project with { Run = _runs.View, HostsRuns = _runs.Hosts };

    /// <summary>The project the feed just read, before it is drawn: the hosted run learns the pause and who holds the run.</summary>
    private void SeeSnapshot(ProjectSnapshot? snapshot) => _runs.OnSnapshot(snapshot);
}
