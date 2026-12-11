using System.ComponentModel;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation.Peers;

namespace Kodemancer.App;

/// <summary>
/// M3-28 (gap1/CloseRunning): closing the window while a run is live asks first. The close is cancelled, the dialog shows, and
/// after "Close when safe" the window closes by itself once the run has stopped at its safe point. Nothing waits on the UI thread.
/// </summary>
public sealed partial class ShellWindow
{
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeAllowed)
            return;
        if (!ViewModel.RequestWindowClose())
            args.Cancel = true; // the dialog is open (or already finishing); WindowCanClose follows when the run has stopped
    }

    /// <summary>The run stopped after "Close when safe": the close goes through this time.</summary>
    private void CloseWhenSafe() => DispatcherQueue.TryEnqueue(() =>
    {
        _closeAllowed = true;
        Close();
    });

    private void OnCloseRunningChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CloseRunningViewModel.IsOpen):
                ShowOverlay(ViewModel.CloseRunning.IsOpen ? _closeDialog : null, _closeDialog.FocusPrimary);
                break;
            case nameof(CloseRunningViewModel.IsFinishing) when ViewModel.CloseRunning.IsFinishing:
                // The question became "Finishing the current step…": said once, as the frame's inset appears.
                Appear(_closeDialog.FinishingPart, MotionMoment.LoadingToContent);
                var peer = FrameworkElementAutomationPeer.FromElement(_closeDialog.FinishingHeading)
                           ?? FrameworkElementAutomationPeer.CreatePeerForElement(_closeDialog.FinishingHeading);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                break;
        }
    }
}
