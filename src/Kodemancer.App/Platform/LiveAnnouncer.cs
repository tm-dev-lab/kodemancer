using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-12 review F-01: raises a polite or assertive live region (the element's <c>AutomationProperties.LiveSetting</c>) once per
/// real change of what it says, as the title bar chip and the paused banner do: the same text again is not announced, and
/// an empty text (the region hidden) forgets the last one, so it is announced again when it comes back. The event is raised
/// after layout, once x:Bind has put the new text in place and the element is visible.
/// </summary>
internal sealed class LiveAnnouncer
{
    private readonly Dictionary<FrameworkElement, string> _last = [];

    public void Announce(FrameworkElement element, string text)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (string.IsNullOrEmpty(text))
        {
            _last.Remove(element);
            return;
        }
        if (_last.TryGetValue(element, out var before) && string.Equals(before, text, StringComparison.Ordinal))
            return;
        _last[element] = text;
        element.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (element.Visibility != Visibility.Visible || element.XamlRoot is null)
                return;
            var peer = FrameworkElementAutomationPeer.FromElement(element) ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }
}
