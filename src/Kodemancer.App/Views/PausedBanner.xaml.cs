using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-24 UI part B: the paused banner. Announced once when everything becomes paused (a real change); S10's appearance outside screenshots.</summary>
public sealed partial class PausedBanner : UserControl
{
    private readonly MotionGate _motion;

    internal PausedBanner(BoardHostViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    public BoardHostViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(BoardHostViewModel.ShowPaused) || !ViewModel.ShowPaused)
            return;
        if (_motion.Animates)
            Motion.Appear(this, MotionMoment.EmptyOrErrorState, _motion.Reduced);
        var peer = FrameworkElementAutomationPeer.FromElement(PausedTitle) ?? FrameworkElementAutomationPeer.CreatePeerForElement(PausedTitle);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
