using System.Numerics;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Kodemancer.App.Views;

/// <summary>M3-12: the Proof panel, and the Proof moment it plays when the task on screen becomes Delivered.</summary>
public sealed partial class ProofPanel : UserControl
{
    private readonly MotionGate _motion;

    internal ProofPanel(ReviewViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
    }

    public ReviewViewModel ViewModel { get; }

    /// <summary>
    /// The Proof moment (premium bar 2): one hairline sweeps along the panel's top edge and fades, the badge settles
    /// (cross-fade, no scramble), 320 ms decelerate. Reduced motion: the badge cross-fades in 100 ms, nothing sweeps. Narrator
    /// hears the new badge once: this runs only on the real change (<see cref="ReviewViewModel.ProofMoment"/>).
    /// </summary>
    internal void PlayProofMoment()
    {
        Announce();
        if (!_motion.Animates)
            return;
        var spec = MotionCatalog.For(MotionMoment.ProofMoment, _motion.Reduced);
        Motion.Appear(ProofBadgeBox, MotionMoment.ProofMoment, _motion.Reduced);
        if (_motion.Reduced || ProofSweep.ActualWidth <= 0)
            return;
        var visual = ElementCompositionPreview.GetElementVisual(ProofSweep);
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

    private void Announce()
    {
        var peer = FrameworkElementAutomationPeer.FromElement(ProofBadge) ?? FrameworkElementAutomationPeer.CreatePeerForElement(ProofBadge);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
