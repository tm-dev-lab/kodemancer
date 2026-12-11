using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-13 review round 2: Check again on a feature whose final check could not run (<c>held_not_checked</c>). The app runs that
/// feature once more: the runner checks again (a saved UNAVAILABLE verdict is verified again) and hands off only if it passes.
/// </summary>
public sealed partial class ProjectRuns
{
    /// <summary>The code of a Check again refused while a run is live here or elsewhere, or the project is paused.</summary>
    public const string RunBusyCode = "run_busy";

    /// <summary>Starts <paramref name="specId"/>'s run again; null when it started, else the coded reason (never thrown).</summary>
    public PresentationError? CheckFinalAgain(string specId)
    {
        ArgumentException.ThrowIfNullOrEmpty(specId);
        if (_session is not { } session)
            return new PresentationError(RunBusyCode, "this window hosts no run");
        if (session.Status.Phase is not (SessionPhase.NotOpened or SessionPhase.Idle) || _paused || session.Status.Paused || _elsewhere)
            return new PresentationError(RunBusyCode, "a run is live or the project is paused; one run at a time per project");
        var started = session.Start(specId);
        Started(started);
        return started.IsSuccess ? null : new PresentationError(started.Error.Code, started.Error.Detail);
    }
}
