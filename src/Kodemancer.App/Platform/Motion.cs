using System.Numerics;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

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

    public static void Appear(UIElement element, MotionMoment moment, bool reduced)
    {
        ArgumentNullException.ThrowIfNull(element);
        var spec = MotionCatalog.For(moment, reduced);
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

        if (spec.Kind == MotionKind.FadeRise && spec.RisePx > 0)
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
