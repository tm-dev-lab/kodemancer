namespace Kodemancer.Presentation.Shell;

/// <summary>The moments of the approved storyboard (S10): the shell's (M3-05) and the Board's (M3-06).</summary>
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

    /// <summary>A card slides to its new column (Composition implicit offset), 240 ms decelerate; reduced: appears in place, 100 ms.</summary>
    CardChangesColumn,

    /// <summary>Confirm: a card reaching Delivered resolves muted to success, 240 ms decelerate, its parts 40 ms apart; reduced: set at once, 100 ms.</summary>
    CardReachesDelivered,

    /// <summary>"2 of 5 delivered" and the spend figures cross-fade, 120 ms linear; no counting up.</summary>
    ProgressAndSpend,

    /// <summary>
    /// M3-24: a dialog over the board appears. S10 has no dialog row, so it takes the storyboard's enter: fade in with a 6 px
    /// rise, 180 ms decelerate (as S3b's dialog does).
    /// </summary>
    DialogEnters,

    /// <summary>M3-24: the dialog leaves. S10's exit ("Needs-you panel leaves"): fade out, 120 ms accelerate; no movement.</summary>
    DialogLeaves,

    /// <summary>M3-14: a planner message (questions, the plan line, a state panel) Appears: fade, 6 px rise, 180 ms decelerate.</summary>
    PlannerMessage,

    /// <summary>M3-14: an answered option resolves with Confirm, muted to brand, 240 ms decelerate, questions 40 ms apart.</summary>
    AnswerResolves,

    /// <summary>M3-14: the plan pane fills its task rows: each Appears (180 ms, 6 px rise), 40 ms after the one above.</summary>
    PlanRowFills,

    /// <summary>M3-15: Confirm tick beside a saved Settings field: the tick fades in, 240 ms decelerate.</summary>
    SettingSaved,

    /// <summary>M3-15: a key's state word changes ("Needs a key" to "Key saved"): cross-fade, 120 ms linear.</summary>
    KeyStateChanges,

    /// <summary>M3-15: a Test result, and the Add an AI service form opening: Appear (fade in with a 6 px rise, 180 ms).</summary>
    SettingsAppear,

    /// <summary>
    /// M3-10: a Needs-you panel enters (under the lane, beside the list): Appear with a clip reveal, top to bottom, plus the
    /// 6 px rise and the fade, 180 ms decelerate, on the composition thread.
    /// </summary>
    NeedsYouAppears,

    /// <summary>M3-10: an answered panel resolves with Confirm: its outcome line fades in, muted to success, 240 ms decelerate.</summary>
    NeedsYouResolves,

    /// <summary>M3-10: the panel leaves (S10 "Needs-you panel leaves"): fade out, 120 ms accelerate; no movement.</summary>
    NeedsYouLeaves,

    /// <summary>M3-10: the navigation's count changes: the badge cross-fades, 120 ms linear, never counting.</summary>
    NeedsYouCount,

    /// <summary>
    /// M3-12: the Board card the person opened travels to the Review header (<c>ConnectedAnimationService</c>), 240 ms
    /// decelerate; reduced: the page cross-fades, 100 ms.
    /// </summary>
    ReviewOpensFromCard,

    /// <summary>
    /// M3-12, the Proof moment: a task the person is watching becomes Delivered. One hairline sweep brand → success along the
    /// proof panel's edge, the badge locks, the SHA settles (cross-fade, no scramble), 320 ms decelerate; reduced: 100 ms cross-fade.
    /// </summary>
    ProofMoment,

    /// <summary>M3-12: the tries resolve with Confirm, muted → their result, 240 ms decelerate, 40 ms apart.</summary>
    AttemptResolves,

    /// <summary>M3-12: switching One column and Side by side cross-fades the diff, 120 ms linear.</summary>
    DiffViewSwitch,

    /// <summary>M3-12: details, the changes and an answer's result Appear (fade in with a 6 px rise, 180 ms).</summary>
    ReviewAppear,

    /// <summary>M3-13: a step of the final check's rerun, or a goal, resolves (Confirm: 240 ms cross-fade, 40 ms stagger).</summary>
    RerunResolves,

    /// <summary>M3-13: the fix card, the fallback, the details and the outcome lines appear (Appear: 180 ms, 6 px rise).</summary>
    FinishAppear,

    /// <summary>M3-13: the feature reaches the user's branch while Delivery is shown (the Proof moment's 320 ms sweep).</summary>
    DeliveryProof,

    /// <summary>M3-11: the host-setup request card Appears (clip reveal, fade, 6 px rise, 180 ms decelerate), as a Needs-you panel.</summary>
    HostSetupAppears,

    /// <summary>M3-11: as the check passes, each command's status resolves with Confirm (muted → success, 240 ms decelerate), 40 ms apart.</summary>
    HostSetupStepResolves,

    /// <summary>M3-11: a still-failing check brings its output in with Appear (fade in with a 6 px rise, 180 ms).</summary>
    HostSetupOutputAppears,

    /// <summary>M3-22h (gap5/BoardFinalCheck): the final-check panel appears when the last card reaches Delivered (Appear, 180 ms, 6 px rise).</summary>
    FinalPanelAppears,

    /// <summary>M3-22h (gap5/DeliveredBanner): the ending banner enters (Appear: fade, 6 px rise, 180 ms decelerate).</summary>
    EndingBannerEnters,

    /// <summary>M3-22h: the banner leaves with S10's exit (fade out, 120 ms accelerate, no movement).</summary>
    EndingBannerLeaves,

    /// <summary>M3-22j (gap5/BoardWhoIsWorking): a new step: the step line cross-fades, 120 ms linear; no slide, no count-up.</summary>
    WorkingStepChanges,

    /// <summary>M3-22j: the "Building now" flyout appears (Appear: fade, 6 px rise, 180 ms decelerate).</summary>
    WorkingFlyoutAppears,

    /// <summary>M3-22j: the session ended: the live block leaves with a 120 ms cross-fade and the card returns to its plain border.</summary>
    WorkingBlockLeaves,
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

    /// <summary>M3-10: a clip reveal from the top edge with the fade and the rise of <see cref="FadeRise"/> (Needs-you panels).</summary>
    Reveal,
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
/// M3-05 and M3-06: the motion catalog (brand guide §7, storyboard S10, premium bar 2). With reduced motion (Windows'
/// <c>UISettings.AnimationsEnabled</c> off, or the app's switch on) every translation and slide becomes a 100 ms
/// opacity cross-fade, and the navigation indicator moves at once, as S10's last column says.
/// </summary>
public static class MotionCatalog
{
    public static readonly TimeSpan ReducedCrossFade = TimeSpan.FromMilliseconds(100);

    /// <summary>The skeleton shows only when reading takes longer than this (S10, "Loading to content").</summary>
    public static readonly TimeSpan SkeletonDelay = TimeSpan.FromMilliseconds(300);

    public const double RisePx = 6;

    /// <summary>M3-12: the Proof moment's length (premium bar 2).</summary>
    public static readonly TimeSpan ProofMomentLength = TimeSpan.FromMilliseconds(320);

    /// <summary>Confirm's stagger between a card's parts (S10, "Card reaches Delivered").</summary>
    public static readonly TimeSpan ConfirmStagger = TimeSpan.FromMilliseconds(40);

    /// <summary>
    /// M3-22h (gap5/DeliveredTransition): the hold between "Feature delivered" and the Final report opening by itself. Reading
    /// time, not motion: reduced motion keeps it.
    /// </summary>
    public static readonly TimeSpan ReportOpenHold = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// M3-22j: the live dot's calm breathe: its 22% halo fades to 8% and back over 2.4 s, ease-in-out, forever. Reduced motion,
    /// a screenshot and a window not in front: no breathe, the dot is still at 22%.
    /// </summary>
    public static readonly TimeSpan LiveDotBreathe = TimeSpan.FromMilliseconds(2400);

    public const double LiveDotHaloHigh = 0.22;
    public const double LiveDotHaloLow = 0.08;

    /// <summary>M3-22j: the live dot breathes only with full motion while the window is in front.</summary>
    public static bool LiveDotBreathes(bool reduced, bool animates, bool inFront) => !reduced && animates && inFront;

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
            MotionMoment.PageNavigation or MotionMoment.FirstRunAppear or MotionMoment.EmptyOrErrorState or MotionMoment.DialogEnters
                or MotionMoment.PlannerMessage or MotionMoment.PlanRowFills or MotionMoment.SettingsAppear or MotionMoment.ReviewAppear
                or MotionMoment.HostSetupOutputAppears or MotionMoment.FinalPanelAppears or MotionMoment.EndingBannerEnters
                or MotionMoment.WorkingFlyoutAppears =>
                new MotionSpec(MotionKind.FadeRise, ms180, MotionEasing.Decelerate, RisePx),
            MotionMoment.LoadingToContent => new MotionSpec(MotionKind.FadeRise, ms180, MotionEasing.Decelerate, RisePx, SkeletonDelay),
            MotionMoment.NavigationSelection => new MotionSpec(MotionKind.Slide, ms180, MotionEasing.Decelerate),
            MotionMoment.TitleBarChip or MotionMoment.ProgressAndSpend or MotionMoment.KeyStateChanges or MotionMoment.DiffViewSwitch
                or MotionMoment.WorkingStepChanges or MotionMoment.WorkingBlockLeaves =>
                new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(120), MotionEasing.Linear),
            MotionMoment.CardChangesColumn or MotionMoment.ReviewOpensFromCard => new MotionSpec(MotionKind.Slide, TimeSpan.FromMilliseconds(240), MotionEasing.Decelerate),
            MotionMoment.FinishAppear => new MotionSpec(MotionKind.FadeRise, ms180, MotionEasing.Decelerate, RisePx),
            MotionMoment.RerunResolves => new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(240), MotionEasing.Decelerate),
            MotionMoment.ProofMoment or MotionMoment.DeliveryProof => new MotionSpec(MotionKind.Slide, ProofMomentLength, MotionEasing.Decelerate),
            MotionMoment.CardReachesDelivered or MotionMoment.AnswerResolves or MotionMoment.SettingSaved or MotionMoment.AttemptResolves
                or MotionMoment.HostSetupStepResolves =>
                new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(240), MotionEasing.Decelerate),
            MotionMoment.DialogLeaves or MotionMoment.NeedsYouLeaves or MotionMoment.EndingBannerLeaves => new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(120), MotionEasing.Accelerate),
            MotionMoment.NeedsYouAppears or MotionMoment.HostSetupAppears => new MotionSpec(MotionKind.Reveal, ms180, MotionEasing.Decelerate, RisePx),
            MotionMoment.NeedsYouResolves => new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(240), MotionEasing.Decelerate),
            MotionMoment.NeedsYouCount => new MotionSpec(MotionKind.CrossFade, TimeSpan.FromMilliseconds(120), MotionEasing.Linear),
            _ => throw new ArgumentOutOfRangeException(nameof(moment), moment, null),
        };
    }

    /// <summary>
    /// M3-14: the moment for the <paramref name="index"/>-th item of a staggered group (plan rows, answered questions): 40 ms
    /// after the one before. Reduced motion has no stagger: everything cross-fades together in 100 ms.
    /// </summary>
    public static MotionSpec Staggered(MotionMoment moment, int index, bool reduced)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var spec = For(moment, reduced);
        return reduced ? spec : spec with { Delay = spec.Delay + (ConfirmStagger * index) };
    }

    /// <summary>Reduced when Windows turned animations off or the user's switch is on.</summary>
    public static bool IsReduced(bool systemAnimationsEnabled, bool userReducedMotion) => !systemAnimationsEnabled || userReducedMotion;
}
