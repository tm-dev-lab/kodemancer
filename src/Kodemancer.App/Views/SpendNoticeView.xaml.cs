using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-24 UI part B: the 80% notice in the lane's Needs-you slot. Announced once when it appears (a real change), with the S10
/// empty-or-error appearance outside screenshot runs.
/// </summary>
public sealed partial class SpendNoticeView : UserControl
{
    private readonly RaiseLimitFlyout _raise;
    private readonly MotionGate _motion;

    internal SpendNoticeView(BoardHostViewModel viewModel, RaiseLimitFlyout raise, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _raise = raise ?? throw new ArgumentNullException(nameof(raise));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    public BoardHostViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(BoardHostViewModel.Notice) || ViewModel.Notice is null)
            return;
        if (_motion.Animates)
            Motion.Appear(this, MotionMoment.EmptyOrErrorState, _motion.Reduced);
        var peer = FrameworkElementAutomationPeer.FromElement(NoticeTitle) ?? FrameworkElementAutomationPeer.CreatePeerForElement(NoticeTitle);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnRaise(object sender, RoutedEventArgs e)
    {
        ViewModel.RaiseActiveCommand.Execute(null);
        _raise.ShowAt(RaiseButton);
    }
}
