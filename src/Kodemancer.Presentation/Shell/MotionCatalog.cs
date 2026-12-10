namespace Kodemancer.Presentation.Shell;

/// <summary>The shell's moments of the approved storyboard (S10) that M3-05 implements.</summary>
public enum MotionMoment
{
    /// <summary>New page fades in, rises 6 px (Fluent entrance), 180 ms decelerate.</summary>
    PageNavigation,

    /// <summary>The navigation's selection indicator slides to the new item, 180 ms decelerate.</summary>
    NavigationSelection,

    /// <summary>First run and Open project: the panel and the recent list appear, 6 px rise, 180 ms.</summary>
    FirstRunAppear,

    /// <summary>Skeleton only if reading takes over 300 ms; the content then appears, 180 ms.</summary>
    LoadingToContent,

    /// <summary>Title bar chips: status and spend text cross-fade, 120 ms linear.</summary>
    TitleBarChip,

    /// <summary>Empty and error states replace the lane in place, 6 px rise, 180 ms.</summary>
    EmptyOrErrorState,
}

public enum MotionKind
{
    /// <summary>Opacity 0 → 1 with a rise of <see cref="MotionSpec.RisePx"/> (enter).</summary>
    FadeRise,

    /// <summary>Opacity only (the cross-fades, and every reduced-motion replacement).</summary>
    CrossFade,

    /// <summary>A move that slides.</summary>
    Slide,

    /// <summary>No animation: the change is shown at once.</summary>
    Instant,
}

public enum MotionEasing
{
    /// <summary>Fluent decelerate, <c>cubic-bezier(0.1, 0.9, 0.2, 1.0)</c> (enter, confirm).</summary>
    Decelerate,

    /// <summary>Fluent accelerate, <c>cubic-bezier(0.7, 0.0, 1.0, 0.5)</c> (exit).</summary>
    Accelerate,

    Linear,
}

/// <summary>One animation as data: what moves, for how long, on which curve. No overshoot, no scale (brand guide §7).</summary>
public sealed record MotionSpec(MotionKind Kind, TimeSpan Duration, MotionEasing Easing, double RisePx = 0, TimeSpan Delay = default)
{
    /// <summary>The control points of <see cref="Easing"/> (x1, y1, x2, y2).</summary>
    public (float X1, float Y1, float X2, float Y2) Bezier => Easing switch
    {
        MotionEasing.Decelerate => (0.1f, 0.9f, 0.2f, 1.0f),
        MotionEasing.Accelerate => (0.7f, 0.0f, 1.0f, 0.5f),
        _ => (0f, 0f, 1f, 1f),
    };
}

/// <summary>
/// M3-05: the shell's motion catalog (brand guide §7, storyboard S10, premium bar 2). With reduced motion (Windows'
/// <c>UISettings.AnimationsEnabled</c> off, or the app's switch on) every translation and slide becomes a 100 ms
/// opacity cross-fade, and the navigation indicator moves at once, as S10's last column says.
/// </summary>
public static class MotionCatalog
{
    public static readonly TimeSpan ReducedCrossFade = TimeSpan.FromMilliseconds(100);

    /// <summary>The skeleton shows only when reading takes longer than this (S10, "Loading to content").</summary>
    public static readonly TimeSpan SkeletonDelay = TimeSpan.FromMilliseconds(300);

    public const double RisePx = 6;

    public static IReadOnlyList<MotionMoment> All { get; } = Enum.GetValues<MotionMoment>();

    public static MotionSpec For(MotionMoment moment, bool reduced)
    {
        var ms180 = TimeSpan.FromMilliseconds(180);
        if (reduced)
        {
            return moment == MotionMoment.NavigationSelection
                ? new MotionSpec(MotionKind.Instant, TimeSpan.Zero, MotionEasing.Linear)
                : new MotionSpec(MotionKind.CrossFade, ReducedCrossFade, MotionEasing.Linear);
        }
        return moment switch
        {
            MotionMoment.PageNavigation or MotionMoment.FirstRunAppear or MotionMoment.EmptyOrErrorState =>
                new MotionSpec(MotionKind.FadeRise, ms180, MotionEasing.Decelerate, RisePx),
            MotionMoment.LoadingToContent => new MotionSpec(MotionKind.FadeRise, ms180, MotionEasing.Decelerate, RisePx, SkeletonDelay),
            MotionMoment.NavigationSelection => new MotionSpec(MotionKind.Slide, ms180, MotionEasing.Decelerate),
            MotionMoment.TitleBarChip => new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(120), MotionEasing.Linear),
            _ => throw new ArgumentOutOfRangeException(nameof(moment), moment, null),
        };
    }

    /// <summary>Reduced when Windows turned animations off or the user's switch is on.</summary>
    public static bool IsReduced(bool systemAnimationsEnabled, bool userReducedMotion) => !systemAnimationsEnabled || userReducedMotion;
}
