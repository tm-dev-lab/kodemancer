using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;

namespace Kodemancer.App.Probes;

/// <summary>
/// A Composition implicit animation (Offset, 240 ms, Fluent decelerate) and a connected animation. The elapsed time
/// until completion is the evidence that they ran: an animation that is skipped completes almost at once.
/// </summary>
internal static class MotionProbe
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static async Task<object?> ImplicitOffsetAsync(UIElement host)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var sprite = compositor.CreateSpriteVisual();
        sprite.Size = new Vector2(40, 40);
        sprite.Brush = compositor.CreateColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x4C, 0xC2, 0xFF));
        ElementCompositionPreview.SetElementChildVisual(host, sprite);

        var decelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f));
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.Target = "Offset";
        move.InsertExpressionKeyFrame(1.0f, "this.FinalValue", decelerate);
        move.Duration = Duration;
        var implicitAnimations = compositor.CreateImplicitAnimationCollection();
        implicitAnimations["Offset"] = move;
        sprite.ImplicitAnimations = implicitAnimations;

        var implicitMs = await TimeBatchAsync(compositor, () => sprite.Offset = new Vector3(240, 4, 0));

        // Control: an explicit animation in its own batch. If this one takes ~240 ms and the implicit one finishes at
        // once, the batch does not track implicit animations; if both finish at once, animations are off.
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0.0f, 1.0f);
        fade.InsertKeyFrame(1.0f, 0.5f, decelerate);
        fade.Duration = Duration;
        var explicitMs = await TimeBatchAsync(compositor, () => sprite.StartAnimation("Opacity", fade));

        return new Dictionary<string, object?>
        {
            ["durationMs"] = Duration.TotalMilliseconds,
            ["implicitOffsetElapsedMs"] = implicitMs,
            ["explicitOpacityElapsedMs"] = explicitMs,
            ["finalOffsetX"] = sprite.Offset.X,
        };
    }

    /// <summary>Milliseconds until a scoped batch around <paramref name="start"/> completes; null on timeout.</summary>
    private static async Task<double?> TimeBatchAsync(Compositor compositor, Action start)
    {
        var completed = new TaskCompletionSource<double>();
        var clock = Stopwatch.StartNew();
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => completed.TrySetResult(clock.Elapsed.TotalMilliseconds);
        start();
        batch.End();
        return await Task.WhenAny(completed.Task, Task.Delay(Timeout)) == completed.Task
            ? Math.Round(completed.Task.Result)
            : null;
    }

    public static async Task<object?> ConnectedAsync(UIElement source, UIElement target)
    {
        var service = ConnectedAnimationService.GetForCurrentView();
        var animation = service.PrepareToAnimate("m3-01", source);
        target.Visibility = Visibility.Visible;
        target.UpdateLayout();

        var completed = new TaskCompletionSource<double>();
        var clock = Stopwatch.StartNew();
        animation.Completed += (_, _) => completed.TrySetResult(clock.Elapsed.TotalMilliseconds);
        var started = animation.TryStart(target);
        var finished = started && await Task.WhenAny(completed.Task, Task.Delay(Timeout)) == completed.Task;
        return new Dictionary<string, object?>
        {
            ["defaultDurationMs"] = service.DefaultDuration.TotalMilliseconds,
            ["tryStart"] = started,
            ["completed"] = finished,
            ["elapsedMs"] = finished ? Math.Round(completed.Task.Result) : null,
        };
    }
}
