using Kodemancer.App.Platform;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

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
        Motion.Appear(ProofBadgeBox, MotionMoment.ProofMoment, _motion.Reduced);
        Motion.Sweep(ProofSweep, MotionMoment.ProofMoment, _motion.Reduced);
    }

    private void Announce()
    {
        var peer = FrameworkElementAutomationPeer.FromElement(ProofBadge) ?? FrameworkElementAutomationPeer.CreatePeerForElement(ProofBadge);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
