using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-24 (gap3/Paused inset): the title bar control's state.</summary>
public enum PauseState
{
    /// <summary>Nothing runs and nothing is paused: the control is not drawn.</summary>
    Hidden,

    /// <summary>A run is live: "Pause".</summary>
    Pause,

    /// <summary>The Pause is on and the live run finishes its current step: "Pausing…", disabled.</summary>
    Pausing,

    /// <summary>The Pause is on and nothing runs: "Resume".</summary>
    Resume,
}

/// <summary>
/// M3-24 (9), owner recommendations 1, 4 and 5 (gap3): the one Pause for the whole project, beside the title bar chip on every
/// page, quiet (never accent), in any mode. It shows whenever something runs or the project is paused. A pause is the user's
/// own act, so it is never a Needs-you item. Its state comes from the snapshot (the pause file and the live run lock), so a
/// pause made from the command line or another window reads the same here.
/// </summary>
public sealed record PauseControl(PauseState State)
{
    public static readonly PauseControl Hidden = new(PauseState.Hidden);

    public bool IsVisible => State != PauseState.Hidden;

    public bool IsEnabled => State is PauseState.Pause or PauseState.Resume;

    /// <summary>The button's word: "Pause", "Pausing…", "Resume".</summary>
    public string Text => State switch
    {
        PauseState.Pausing => AutonomyText.Pausing,
        PauseState.Resume => AutonomyText.Resume,
        _ => AutonomyText.Pause,
    };

    /// <summary>What Narrator reads: "Pause all work", "Resume all work", or that the current step finishes first.</summary>
    public string Name => State switch
    {
        PauseState.Pausing => AutonomyText.PausingName,
        PauseState.Resume => AutonomyText.ResumeAll,
        _ => AutonomyText.PauseAll,
    };

    /// <summary>The tooltip, with the shortcut (accelerator tooltips are hidden app-wide, so the key is named here).</summary>
    public string ToolTip => State == PauseState.Pausing ? AutonomyText.PausingName : Name + AutonomyText.Shortcut;

    /// <summary>The harness's word (scene report): empty, <c>pause</c>, <c>pausing</c> or <c>paused</c>. Not shown.</summary>
    public string Word => State switch
    {
        PauseState.Pause => "pause",
        PauseState.Pausing => "pausing",
        PauseState.Resume => "paused",
        _ => string.Empty,
    };

    /// <summary>Pause while a run is live; Pausing while the pause file is there and the run still is; Resume once it stopped.</summary>
    public static PauseControl For(ProjectView? project)
    {
        if (project?.Snapshot is not { } snapshot)
            return Hidden;
        // M3-28: a run the app hosts counts from the moment it starts until it has stopped, ahead of the lock on disk.
        var running = snapshot.Active?.Running?.Kind == RunningKind.Running || project.Run.IsLive || project.Run.Activity == RunActivity.Stopping;
        return snapshot.Paused ? new(running ? PauseState.Pausing : PauseState.Resume)
            : running ? new(PauseState.Pause)
            : Hidden;
    }
}
