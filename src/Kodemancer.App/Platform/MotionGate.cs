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

    private bool _reduced;
    private bool _inFront = true;

    public bool Reduced
    {
        get => _reduced;
        set
        {
            if (_reduced == value)
                return;
            _reduced = value;
            Changed?.Invoke();
        }
    }

    /// <summary>M3-22j: the window is in front (activated); a calm loop such as the live dot's breathe stops when it is not.</summary>
    public bool InFront
    {
        get => _inFront;
        set
        {
            if (_inFront == value)
                return;
            _inFront = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Told when <see cref="Reduced"/> or <see cref="InFront"/> changes (views with a running loop re-check it).</summary>
    public event Action? Changed;

    public bool Animates => !Screenshot || liveMotion;
}
