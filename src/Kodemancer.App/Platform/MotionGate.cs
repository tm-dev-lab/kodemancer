namespace Kodemancer.App.Platform;

/// <summary>
/// What the views ask before they animate: screenshot runs show settled states only (M3-01 f), so they never animate,
/// unless the harness keeps motion on (M3-16 <c>--live-motion</c>: the captures then follow the moments played);
/// otherwise motion is full or reduced (<see cref="Presentation.Shell.MotionCatalog.IsReduced"/>). One instance per window,
/// kept current by the shell when the preference changes.
/// </summary>
internal sealed class MotionGate(bool screenshot, bool liveMotion = false)
{
    public bool Screenshot { get; } = screenshot;

    public bool Reduced { get; set; }

    public bool Animates => !Screenshot || liveMotion;
}
