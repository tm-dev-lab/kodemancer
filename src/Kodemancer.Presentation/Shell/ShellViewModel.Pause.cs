using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-24 UI part B (owner recommendations 1, 4 and 5, gap3): the one Pause for the open project, in the title bar on every page
/// and on Ctrl+Shift+P. It writes or removes <c>state/project.pause.json</c> through Hosting's <see cref="ProjectPause"/>: every
/// run of the project, the command line's included, stops at its next safe point (review F-05) and nothing starts until Resume.
/// The app does not host the run yet (M3-07's session is not owned by the shell), so the file is the whole act; the state shown
/// comes back from the snapshot (the pause file and the run lock), and is shown at once after a successful write.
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
        if (Project is not { Snapshot: { } snapshot } project || !Pause.IsEnabled)
            return;
        var paths = new DeliveryPaths(project.Root);
        var resume = Pause.State == PauseState.Resume;
        var failed = _services.PauseWrite(paths, !resume, _services.Time.GetUtcNow());
        if (failed is not null)
        {
            Board.PauseFailed(resume ? AutonomyText.ResumeNotSaved : AutonomyText.PauseNotSaved, new PresentationError(failed.Code, failed.Detail));
            return;
        }
        Board.PauseFailed(null, null);
        // Shown at once; the feed reads the same file a moment later (and the run lock tells Pausing from Paused).
        Show(project with { Snapshot = snapshot with { Paused = !resume } });
    }
}
