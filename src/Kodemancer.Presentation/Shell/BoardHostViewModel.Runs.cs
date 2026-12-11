using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-28 on the Board: the run the app hosts, laid over the lane. A command waiting for an answer reads "Waiting for you: a
/// command" (never a silent "Working on"); a run the command line holds says so; a run that could not start shows one plain
/// line, its code, and Try again (premium bar 3). Approvals themselves are M3-10's panel.
/// </summary>
public sealed partial class BoardHostViewModel
{
    private RunView _run = RunView.None;
    private bool _hostsRuns;

    /// <summary>The Board's Try again after a run could not start (the shell starts what can run).</summary>
    public Action? TryAgain { get; set; }

    /// <summary>The Board's Continue (the shell starts what can go on: the feature left part-way, else the next approved one).</summary>
    public Action? ContinueRun { get; set; }

    /// <summary>Nothing runs and something can go on: the Continue line (owner, M3-28: opening a project never starts spending).</summary>
    [ObservableProperty]
    public partial bool ShowContinue { get; private set; }

    [ObservableProperty]
    public partial string ContinueText { get; private set; } = string.Empty;

    /// <summary>The hosted run could not start or failed: the plain line, with the code beside; null otherwise.</summary>
    [ObservableProperty]
    public partial PresentationError? RunProblem { get; private set; }

    [ObservableProperty]
    public partial string RunProblemText { get; private set; } = string.Empty;

    private void ApplyRun(ProjectView project)
    {
        _run = project.Run;
        _hostsRuns = project.HostsRuns;
        RunProblem = _run.Activity == RunActivity.Failed ? _run.Problem : null;
        RunProblemText = RunProblem is { } p ? RunText.NotStarted(p.Code) : string.Empty;
        ShowContinue = _run.CanContinue;
        ContinueText = _run.CanContinue ? RunText.ReadyToGoOn(project.Snapshot?.Active?.Title) : string.Empty;
    }

    /// <summary>The lane's running line with the hosted run's live state (the files do not hold a waiting command).</summary>
    private LaneDisplay Hosted(LaneDisplay display, LaneView lane, bool paused)
    {
        // Review note 5: while Pause (or a close) winds the run down, the lane says so, never "Working on".
        if (paused && (_run.IsLive || _run.Activity == RunActivity.Stopping))
            return display with { Running = AutonomyText.Pausing, RunningTone = RunningTone.Paused, RunNote = null };
        if (_run.Activity == RunActivity.Stopping)
            return display with { Running = RunText.Stopping, RunningTone = RunningTone.Paused, RunNote = null };
        if (_run.Activity == RunActivity.WaitingForYou)
            return display with { Running = RunText.WaitingForCommand, RunningTone = RunningTone.Waiting, RunNote = null };
        if (_hostsRuns && lane.RunElsewhere)
            return display with { RunNote = RunText.FromCommandLine };
        return display;
    }

    [RelayCommand]
    private void Continue()
    {
        ShowContinue = false;
        ContinueRun?.Invoke();
    }

    [RelayCommand]
    private void TryRun()
    {
        RunProblem = null;
        RunProblemText = string.Empty;
        TryAgain?.Invoke();
    }
}
