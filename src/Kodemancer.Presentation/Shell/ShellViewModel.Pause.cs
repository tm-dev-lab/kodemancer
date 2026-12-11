using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-24 UI part B (owner recommendations 1, 4 and 5, gap3): the one Pause for the open project, in the title bar on every page
/// and on Ctrl+Shift+P. It writes or removes <c>state/project.pause.json</c> through Hosting's <see cref="ProjectPause"/>: every
/// run of the project, the command line's included, stops at its next safe point (review F-05) and nothing starts until Resume.
/// M3-28: a run the app hosts is paused through its session (<see cref="ProjectRuns.Pause"/>), which writes the same file and
/// stops the run at its next safe point; a command-line run through the file alone. The state shown comes back from the
/// snapshot (the pause file and the run lock) and the session, and is shown at once after a successful write.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>The title bar control (hidden, Pause, Pausing…, Resume).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseWord))]
    [NotifyCanExecuteChangedFor(nameof(TogglePauseCommand))]
    public partial PauseControl Pause { get; private set; }

    /// <summary>The harness's word for the control (scene report). Not shown.</summary>
    public string PauseWord => Pause.Word;

    private bool CanTogglePause() => Pause.IsEnabled;

    /// <summary>Pause while something runs, Resume while paused; nothing while the current step finishes ("Pausing…").</summary>
    [RelayCommand(CanExecute = nameof(CanTogglePause))]
    private void TogglePause()
    {
        if (Project is not { Snapshot: not null } project || !Pause.IsEnabled)
            return;
        var resume = Pause.State == PauseState.Resume;
        // M3-38 review F-01: Resume of a hosted run starts work, so it asks for the Git name and email first.
        if (resume && _runs.Session is not null && project.Run.Activity != RunActivity.Elsewhere)
            ResumeWithIdentity(() => ApplyPause(resume: true));
        else
            ApplyPause(resume);
    }

    private void ApplyPause(bool resume)
    {
        if (Project is not { Snapshot: { } snapshot } project)
            return;
        var paths = new DeliveryPaths(project.Root);
        // M3-28: a run the app hosts is paused through its session (it stops at its next safe point; Resume starts it again).
        // A command-line run, or no hosted session, is paused through the file alone, which every run reads.
        var failed = _runs.Session is not null && project.Run.Activity != RunActivity.Elsewhere
            ? Hosted(resume ? _runs.Resume() : _runs.Pause())
            : _services.PauseWrite(paths, !resume, _services.Time.GetUtcNow());
        if (failed is not null)
        {
            Board.PauseFailed(resume ? AutonomyText.ResumeNotSaved : AutonomyText.PauseNotSaved, new PresentationError(failed.Code, failed.Detail));
            return;
        }
        Board.PauseFailed(null, null);
        // Shown at once; the feed reads the same file a moment later (and the run lock tells Pausing from Paused).
        Show(project with { Snapshot = snapshot with { Paused = !resume } });
    }

    private static DeliveryError? Hosted(Result<Session.SessionStatus, Session.SessionError>? done) =>
        done is { IsSuccess: false } failed ? new DeliveryError(failed.Error.Code, failed.Error.Detail) : null;
}
