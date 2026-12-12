using System.Numerics;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-05: plays the motion catalog (<see cref="MotionCatalog"/>, premium bar 6) on Composition visuals: a fade with a
/// small rise, or a cross-fade when motion is reduced (the Windows setting or the app's switch). Off the layout path,
/// so text never reflows while it moves.
/// </summary>
internal static class Motion
{
    /// <summary>Whether Windows asks for fewer animations ("Animation effects" off; CI runners have it off).</summary>
    public static bool SystemAnimationsEnabled => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>
    /// M3-06, "Card changes column": while on, any change of the element's layout offset (a card arranged in another
    /// column) slides there on the composition thread, 240 ms decelerate (Composition implicit animation). Off: it jumps.
    /// </summary>
    public static void Moves(UIElement element, bool on)
    {
        ArgumentNullException.ThrowIfNull(element);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!on)
        {
            visual.ImplicitAnimations = null;
            return;
        }
        var spec = MotionCatalog.For(MotionMoment.CardChangesColumn, reduced: false);
        var compositor = visual.Compositor;
        var (x1, y1, x2, y2) = spec.Bezier;
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = "Offset";
        slide.InsertExpressionKeyFrame(1f, "this.FinalValue", compositor.CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2)));
        slide.Duration = spec.Duration;
        var implicitAnimations = compositor.CreateImplicitAnimationCollection();
        implicitAnimations["Offset"] = slide;
        visual.ImplicitAnimations = implicitAnimations;
    }

    /// <summary>
    /// M3-12 and M3-16, "Review opens from the card": the connected animation's length and curve come from the catalog (240 ms
    /// decelerate) instead of the service's defaults. Set on the service before the card is prepared; the Review header then
    /// starts it with the basic configuration, which uses these values.
    /// </summary>
    public static void Travel(ConnectedAnimationService service, UIElement source)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(source);
        var spec = MotionCatalog.For(MotionMoment.ReviewOpensFromCard, reduced: false);
        var (x1, y1, x2, y2) = spec.Bezier;
        service.DefaultDuration = spec.Duration;
        service.DefaultEasingFunction = ElementCompositionPreview.GetElementVisual(source).Compositor
            .CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2));
    }

    /// <summary>
    /// M3-06, "Card reaches Delivered" (Confirm): the success layer over a muted one fades in, so the colour resolves muted
    /// to success, 240 ms decelerate after the 40 ms stagger; reduced motion sets it within 100 ms (S10).
    /// </summary>
    public static void Confirm(UIElement successLayer, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(successLayer);
        var spec = MotionCatalog.For(MotionMoment.CardReachesDelivered, reduced);
        Fade(successLayer, spec with { Delay = reduced ? TimeSpan.Zero : MotionCatalog.ConfirmStagger });
    }

    /// <summary>M3-14: the <paramref name="index"/>-th item of a staggered group (plan rows fill, answered options resolve).</summary>
    public static void Staggered(UIElement element, MotionMoment moment, int index, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(element);
        Fade(element, MotionCatalog.Staggered(moment, index, reduced));
    }

    public static void Appear(UIElement element, MotionMoment moment, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(element);
        Fade(element, MotionCatalog.For(moment, reduced));
    }

    /// <summary>
    /// The Proof moment's hairline (premium bar 2; M3-12, shared with M3-13's delivery): the line grows from its left edge to
    /// full width and fades out, on the moment's curve. Reduced motion, or a line not laid out yet: nothing sweeps.
    /// </summary>
    public static void Sweep(UIElement line, MotionMoment moment, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (reduced || line.ActualSize.X <= 0)
            return;
        var spec = MotionCatalog.For(moment, reduced);
        var visual = ElementCompositionPreview.GetElementVisual(line);
        var compositor = visual.Compositor;
        var (x1, y1, x2, y2) = spec.Bezier;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2));
        visual.CenterPoint = Vector3.Zero;
        var sweep = compositor.CreateVector3KeyFrameAnimation();
        sweep.InsertKeyFrame(0f, new Vector3(0, 1, 1));
        sweep.InsertKeyFrame(1f, Vector3.One, easing);
        sweep.Duration = spec.Duration;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 1f);
        fade.InsertKeyFrame(0.7f, 1f);
        fade.InsertKeyFrame(1f, 0f);
        fade.Duration = spec.Duration;
        visual.StartAnimation("Scale", sweep);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// M3-22j, the live dot's calm breathe: the halo goes from 22% to 8% and back over 2.4 s, ease-in-out, forever, on the
    /// composition thread. <paramref name="halo"/> is a wrapper at full opacity around the 22% ellipse, so the animation scales it
    /// from 1 to 8/22 and back. Off (reduced motion, a screenshot, a window not in front): it stops at 1, the halo at 22%.
    /// </summary>
    public static void Breathe(UIElement halo, bool on)
    {
        ArgumentNullException.ThrowIfNull(halo);
        var visual = ElementCompositionPreview.GetElementVisual(halo);
        visual.StopAnimation("Opacity");
        visual.Opacity = 1;
        if (!on)
            return;
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0f), new Vector2(0.58f, 1f));
        var low = (float)(MotionCatalog.LiveDotHaloLow / MotionCatalog.LiveDotHaloHigh);
        var breathe = compositor.CreateScalarKeyFrameAnimation();
        breathe.InsertKeyFrame(0f, 1f);
        breathe.InsertKeyFrame(0.5f, low, easing);
        breathe.InsertKeyFrame(1f, 1f, easing);
        breathe.Duration = MotionCatalog.LiveDotBreathe;
        breathe.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", breathe);
    }

    /// <summary>
    /// M3-24, a dialog leaving (S10's exit): opacity to 0 on the moment's curve, then <paramref name="done"/> (the caller
    /// collapses the element); the opacity is set back to 1 so the next appearance starts clean.
    /// </summary>
    public static void Disappear(UIElement element, MotionMoment moment, bool reduced, Action done)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(done);
        var spec = MotionCatalog.For(moment, reduced);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (spec.Kind == MotionKind.Instant || spec.Duration <= TimeSpan.Zero)
        {
            done();
            return;
        }
        var compositor = visual.Compositor;
        var (x1, y1, x2, y2) = spec.Bezier;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 1f);
        fade.InsertKeyFrame(1f, 0f, compositor.CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2)));
        fade.Duration = spec.Duration;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Opacity", fade);
        batch.End();
        batch.Completed += (_, _) =>
        {
            visual.Opacity = 1;
            done();
        };
    }

    /// <summary>
    /// M3-10, a Needs-you panel appearing: an inset clip opens from the top edge down over the same curve as the fade and
    /// the rise. Before the first layout the element has no height; it then only fades and rises (nothing to clip yet).
    /// The clip is removed when the reveal ends, so focus rings and shadows are never cut afterwards.
    /// </summary>
    private static void Reveal(UIElement element, Visual visual, MotionSpec spec, CompositionEasingFunction easing)
    {
        var height = element.ActualSize.Y;
        if (height <= 0)
        {
            return;
        }
        var compositor = visual.Compositor;
        var clip = compositor.CreateInsetClip(0, 0, 0, height);
        visual.Clip = clip;
        var open = compositor.CreateScalarKeyFrameAnimation();
        open.InsertKeyFrame(0f, height);
        open.InsertKeyFrame(1f, 0f, easing);
        open.Duration = spec.Duration;
        open.DelayTime = spec.Delay;
        open.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        clip.StartAnimation("BottomInset", open);
        batch.End();
        batch.Completed += (_, _) => visual.Clip = null;
    }

    private static void Fade(UIElement element, MotionSpec spec)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        if (spec.Kind == MotionKind.Instant || spec.Duration <= TimeSpan.Zero)
        {
            visual.Opacity = 1;
            return;
        }
        var (x1, y1, x2, y2) = spec.Bezier;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2));

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, easing);
        fade.Duration = spec.Duration;
        fade.DelayTime = spec.Delay;
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Opacity", fade);

        if (spec.Kind == MotionKind.Reveal)
        {
            Reveal(element, visual, spec, easing);
        }

        if (spec.Kind is (MotionKind.FadeRise or MotionKind.Reveal) && spec.RisePx > 0)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var rise = compositor.CreateVector3KeyFrameAnimation();
            rise.InsertKeyFrame(0f, new Vector3(0, (float)spec.RisePx, 0));
            rise.InsertKeyFrame(1f, Vector3.Zero, easing);
            rise.Duration = spec.Duration;
            rise.DelayTime = spec.Delay;
            rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation("Translation", rise);
        }
    }
}
