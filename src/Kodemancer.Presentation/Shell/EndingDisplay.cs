using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>The banner's tone: success (seal), info (refresh: the fix runs by itself), warning (hold, or it waits for you).</summary>
public enum EndingTone
{
    Success,
    Info,
    Warning,
}

/// <summary>
/// M3-22h (gap5/DeliveredBanner, DeliveredBannerFailed): one line at the top of the page: the title, the feature and one fact,
/// the action (never a primary) and Dismiss. <see cref="Target"/> is the page the action opens on <see cref="SpecId"/>.
/// </summary>
public sealed record EndingBanner(string SpecId, FeatureEnding Ending, EndingTone Tone, string Title, string Detail, string Action, ShellPage Target)
{
    /// <summary>Dismissed for good per feature and ending: a dismissed gap never hides the later delivery.</summary>
    public string Key => SpecId + ":" + DeliveryEventCodes.Of(Ending);

    /// <summary>What Narrator reads once (role status, polite): "Feature delivered. Online shop for robot dog parts · every goal is met".</summary>
    public string AutomationName => Title + ". " + Detail;
}

/// <summary>M3-22h (gap5/DeliveredToasts): one Windows notification: title, one sentence, one button, and where a click goes.</summary>
public sealed record SystemNotice(string Title, string Body, string Button, string Argument, EndingTone Tone);

/// <summary>What the window can tell about the person, for "the report opens by itself only when the Board is idle".</summary>
/// <param name="InFront">The window is the one in front (not minimized, not behind another window).</param>
/// <param name="TextBoxFocused">Focus is in a text box.</param>
/// <param name="FlyoutOpen">A flyout or popup is open (Decided alone, spend details, a menu).</param>
/// <param name="Dragging">A pointer is pressed (a drag or a selection in progress).</param>
/// <param name="LastKeyAt">When the last key was pressed in the window; null when none was.</param>
public sealed record WindowActivity(bool InFront, bool TextBoxFocused, bool FlyoutOpen, bool Dragging, DateTimeOffset? LastKeyAt)
{
    /// <summary>In front and doing nothing (the view-model tests' default).</summary>
    public static WindowActivity Idle { get; } = new(true, false, false, false, null);
}

/// <summary>The window's activity (the app's: focus, popups, keys, activation; tests: a fake).</summary>
public interface IWindowActivity
{
    WindowActivity Now();
}

/// <summary>A window in front and idle: the default where there is no window (the view-model tests).</summary>
public sealed class IdleWindow : IWindowActivity
{
    public static IdleWindow Instance { get; } = new();

    public WindowActivity Now() => WindowActivity.Idle;
}

/// <summary>Shows a Windows notification (the app's: the Windows App SDK; tests and scenes: a fake that touches no OS).</summary>
public interface ISystemNotices
{
    void Show(SystemNotice notice);
}

/// <summary>No notification at all (Linux, the view-model tests).</summary>
public sealed class NoSystemNotices : ISystemNotices
{
    public static NoSystemNotices Instance { get; } = new();

    public void Show(SystemNotice notice)
    {
    }
}

/// <summary>What one ending does: open the Final report by itself, show the banner, send a notification.</summary>
public sealed record EndingRoute(bool OpenReport, bool Banner, bool Notify);

/// <summary>
/// M3-22h: the rules of a feature's ending (gap5/DeliveredTransition, DeliveredBanner, DeliveredToasts; owner answers 1, 2 and 6)
/// and its words. Pure, so every rule is tested on Linux; the app only reports the window's activity and shows the notification.
/// </summary>
public static class EndingDisplay
{
    /// <summary>No key in the last 2 seconds (owner answer 1).</summary>
    public static readonly TimeSpan KeyQuiet = TimeSpan.FromSeconds(2);

    private const string Scheme = "kodemancer-ending";

    /// <summary>The person is not in the middle of something: no text box, flyout, drag or recent key, and no dialog open.</summary>
    public static bool IsIdle(WindowActivity activity, DateTimeOffset now, bool busy = false)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return !busy && !activity.TextBoxFocused && !activity.FlyoutOpen && !activity.Dragging
            && (activity.LastKeyAt is not { } key || now - key >= KeyQuiet);
    }

    /// <summary>
    /// The report opens by itself only for a delivery, with the window in front, on the Board, idle; otherwise the banner, except
    /// a gap or a hold on the Board (its panel says it). One Windows notification per ending only when the window is not in
    /// front. Nothing else opens by itself.
    /// </summary>
    public static EndingRoute Route(FeatureEnding ending, ShellPage page, WindowActivity activity, DateTimeOffset now, bool busy = false)
    {
        ArgumentNullException.ThrowIfNull(activity);
        var open = ending == FeatureEnding.Delivered && activity.InFront && page == ShellPage.Board && IsIdle(activity, now, busy);
        // On the Board a gap or a hold is said by the lane's own panel; other pages get the banner.
        var banner = !open && !(page == ShellPage.Board && ending is FeatureEnding.FixStarted or FeatureEnding.Held);
        return new EndingRoute(open, banner, !activity.InFront);
    }

    /// <param name="facts">The feature's facts as read after the ending (null when they could not be read: the plain words).</param>
    public static EndingBanner Banner(string specId, FeatureEnding ending, string feature, FinishFacts? facts) => ending switch
    {
        FeatureEnding.Delivered => new(specId, ending, EndingTone.Success, FinishText.BannerDelivered,
            Detail(feature, EveryGoalMet(facts) ? FinishText.BannerEveryGoalMet : FinishText.AddedToYourProject), FinishText.OpenTheFinalReport, ShellPage.Report),
        FeatureEnding.FixStarted => new(specId, ending, EndingTone.Info, FinishText.BannerGap, Detail(feature, FinishText.BannerFixing),
            BoardText.SeeFinalCheck, ShellPage.FinalCheck),
        FeatureEnding.Held => new(specId, ending, EndingTone.Warning, FinishText.BannerOnHold, Detail(feature, FinishText.StillNotMetReason(facts?.Hold)),
            FinishText.OpenTheDelivery, ShellPage.Delivery),
        _ => new(specId, ending, EndingTone.Warning, FinishText.BannerFinished, Detail(feature, FinishText.BannerWaitsForYou),
            FinishText.OpenTheDelivery, ShellPage.Delivery),
    };

    /// <summary>The notification of an ending: one per ending (delivered, gap, on hold, waits for you).</summary>
    public static SystemNotice Notice(EndingBanner banner, string feature, FinishFacts? facts)
    {
        ArgumentNullException.ThrowIfNull(banner);
        var argument = Argument(banner.Target, banner.SpecId);
        return banner.Ending switch
        {
            FeatureEnding.Delivered => new(banner.Title, FinishText.ToastDelivered(feature, EveryGoalMet(facts)), banner.Action, argument, banner.Tone),
            FeatureEnding.FixStarted => new(banner.Title, FinishText.ToastGap(feature, GapCount(facts), facts is not null && FinalJudgement.Unjudged(facts)),
                banner.Action, argument, banner.Tone),
            FeatureEnding.Held => new(banner.Title, FinishText.ToastHeld(feature, facts?.Hold), banner.Action, argument, banner.Tone),
            // Review F-04 (TO CONFIRM WITH THE OWNER): the ending that needs the person gets its notification too.
            _ => new(banner.Title, FinishText.ToastWaits(feature), banner.Action, argument, banner.Tone),
        };
    }

    /// <summary>The notification's activation argument: <c>kodemancer-ending:report:014</c>.</summary>
    public static string Argument(ShellPage page, string specId) =>
        string.Join(':', Scheme, page.ToString().ToLowerInvariant(), specId);

    /// <summary>The page and feature a notification's argument names; null for anything else (only the three ending pages).</summary>
    public static (ShellPage Page, string SpecId)? Parse(string? argument)
    {
        var parts = argument?.Split(':');
        if (parts is not [Scheme, var page, var spec] || spec.Length == 0 || !Core.Delivery.DeliveryIds.IsValid(spec))
            return null;
        ShellPage? target = page switch
        {
            "report" => ShellPage.Report,
            "finalcheck" => ShellPage.FinalCheck,
            "delivery" => ShellPage.Delivery,
            _ => null,
        };
        return target is { } p ? (p, spec) : null;
    }

    /// <summary>The harness's word for the banner (not shown): <c>delivered</c>, <c>gap</c>, <c>held</c>, <c>waits</c>.</summary>
    public static string Word(FeatureEnding ending) => ending switch
    {
        FeatureEnding.Delivered => "delivered",
        FeatureEnding.FixStarted => "gap",
        FeatureEnding.Held => "held",
        _ => "waits",
    };

    private static string Detail(string feature, string fact) => feature + " · " + fact;

    /// <summary>"every goal is met" only with the evidence: a final check that passed (no goals, or facts not read: plain words).</summary>
    private static bool EveryGoalMet(FinishFacts? facts) => facts is { Goals.Count: > 0, Final.Status: Core.Delivery.FinalVerificationStatus.Passed };

    private static int GapCount(FinishFacts? facts) =>
        facts?.Final?.Criteria.Count(c => c.Status != Core.Delivery.FinalCriterionStatus.Met) is > 0 and var n ? n : 1;
}
