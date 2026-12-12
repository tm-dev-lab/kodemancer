namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-22h: the words of a feature's ending outside the Board (gap5/DeliveredBanner, DeliveredBannerFailed, DeliveredToasts,
/// as approved on 2026-12-12; owner answer 2 for a hand-off that waits). The banner and the Windows notification share them;
/// the notification adds one sentence. No codes, commands or amounts.
/// </summary>
public static partial class FinishText
{
    public const string BannerDelivered = "Feature delivered";
    public const string BannerEveryGoalMet = "every goal is met";
    public const string OpenTheFinalReport = "Open the final report";

    /// <summary>The banner's and the notification's title for the first gap (the page's own heading is <see cref="FinalCheckFoundGap"/>).</summary>
    public const string BannerGap = "Final check found a gap";

    public const string BannerFixing = "Kodemancer is fixing it by itself";
    public const string BannerOnHold = "Feature on hold";

    /// <summary>Owner answer 2: the work is finished but not in the project yet, so the banner never says "delivered".</summary>
    public const string BannerFinished = "Feature finished";

    public const string BannerWaitsForYou = "waits for you";

    /// <summary>"one goal is still not met", "two goals are still not met", "a test still fails on the finished work".</summary>
    public static string StillNotMetReason(HoldFacts? hold)
    {
        if (hold is null)
            return "one goal is still not met";
        return hold.NotChecked ? "the final check could not run"
            : hold.TestFailed ? "a test still fails on the finished work"
            : hold.Count == 1 ? "one goal is still not met" : $"{Lower(Count(hold.Count))} goals are still not met";
    }

    /// <summary>What Narrator hears once on the Board when the feature is in the project: "Online shop for robot dog parts is delivered."</summary>
    public static string IsDelivered(string feature) => $"{feature} is delivered.";

    /// <summary>The delivered notification's body: "Online shop for robot dog parts is in your project. Every goal is met."</summary>
    public static string ToastDelivered(string feature, bool everyGoalMet) =>
        everyGoalMet ? $"{feature} is in your project. Every goal is met." : $"{feature} is in your project.";

    /// <summary>"Online shop for robot dog parts: one goal was not met. Kodemancer is fixing it by itself."</summary>
    public static string ToastGap(string feature, int goals, bool testFailed) =>
        $"{feature}: {(testFailed ? "a test failed on the finished work" : goals <= 1 ? "one goal was not met" : Lower(Count(goals)) + " goals were not met")}. Kodemancer is fixing it by itself.";

    /// <summary>"Online shop for robot dog parts: one goal is still not met. It was not added to your project."</summary>
    public static string ToastHeld(string feature, HoldFacts? hold) => $"{feature}: {StillNotMetReason(hold)}. It was not added to your project.";

    /// <summary>Review F-04: "Online shop for robot dog parts is finished and waits for you." (never "delivered").</summary>
    public static string ToastWaits(string feature) => $"{feature} is finished and waits for you.";
}
