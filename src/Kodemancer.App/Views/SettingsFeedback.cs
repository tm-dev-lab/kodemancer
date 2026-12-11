using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: what Settings plays when something is saved or settles: the Confirm tick beside a saved field (240 ms, then it
/// fades back after a moment), the cross-fade of a key's state word, and Appear for a test result or the add form. Narrator
/// hears "Saved" once per save, from the field that was saved (the tick itself is decoration). Screenshot runs show settled
/// states only, so they play nothing and show no tick.
/// </summary>
internal static class SettingsFeedback
{
    private static readonly TimeSpan TickShown = TimeSpan.FromMilliseconds(1600);

    public static void Saved(UIElement tick, UIElement announcer, MotionGate motion)
    {
        ArgumentNullException.ThrowIfNull(tick);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(motion);
        Announce(announcer, SettingsText.Saved);
        if (motion.Screenshot)
            return;
        tick.Opacity = 1;
        Motion.Appear(tick, MotionMoment.SettingSaved, motion.Reduced);
        var timer = tick.DispatcherQueue.CreateTimer();
        timer.Interval = TickShown;
        timer.IsRepeating = false;
        timer.Tick += (t, _) =>
        {
            t.Stop();
            Motion.Disappear(tick, MotionMoment.DialogLeaves, motion.Reduced, () => tick.Opacity = 0);
        };
        timer.Start();
    }

    public static void Play(UIElement element, MotionMoment moment, MotionGate motion)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(motion);
        if (motion.Animates)
            Motion.Appear(element, moment, motion.Reduced);
    }

    /// <summary>
    /// The item an <see cref="Microsoft.UI.Xaml.Controls.ItemsRepeater"/> element shows, read from the source (not assumed to be
    /// the element's DataContext: x:Bind templates do not need one).
    /// </summary>
    public static object? ItemOf(Microsoft.UI.Xaml.Controls.ItemsRepeater repeater, Microsoft.UI.Xaml.Controls.ItemsRepeaterElementPreparedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(repeater);
        ArgumentNullException.ThrowIfNull(args);
        return repeater.ItemsSourceView is { } view && args.Index >= 0 && args.Index < view.Count ? view.GetAt(args.Index) : null;
    }

    /// <summary>A polite Narrator notice from <paramref name="element"/> (only on a real change: callers raise it per save or result).</summary>
    public static void Announce(UIElement element, string text, string activity = "km-settings-saved")
    {
        ArgumentNullException.ThrowIfNull(element);
        var peer = FrameworkElementAutomationPeer.FromElement(element) ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, activity);
    }
}
