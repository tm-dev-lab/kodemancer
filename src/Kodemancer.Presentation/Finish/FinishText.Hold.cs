namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-33: the words of a feature on hold (gap3/HeldPlanFix frames 1, 2, 4 and 5, as approved). "Your main code" is the plain
/// phrase of the frames, kept whatever the base branch is called (the branch name stays behind details). No command, no folder,
/// no code on the main path: Plan the fix replaces "do it yourself".
/// </summary>
public static partial class FinishText
{
    public const string OnHold = "On hold";
    public const string PlanTheFix = "Plan the fix";
    public const string UseAnotherService = "Use another AI service";
    public const string KeptSafe = "The finished work is kept safe. Nothing in your project folder was changed.";
    public const string PlanFixLead = "Plan the fix opens a conversation where the AI explains what went wrong and proposes a fix.";
    public const string StepAgree = "You and the AI agree on a small fix.";
    public const string StepChecked = "It is built and every goal is checked again.";
    public const string StepAdded = "It is added to your main code only once it is proven.";
    public const string ReviewerSawPrefix = "What the reviewer saw: ";
    public const string NotRunBody = "The AI service did not answer, so nobody could check your goals on the finished work. Kodemancer never adds unchecked work to your main code.";
    public const string NothingToFixYet = "There is nothing to fix yet: no goal was found missing, they were just not checked. Check again runs the final check once more, and the feature is added to your main code if every goal is met.";
    public const string TheCheck = "The check";
    public const string MainNotChanged = "The feature is on hold, and your main code was not changed.";

    public static string IsOnHold(string feature) => $"{feature} is on hold";

    /// <summary>"one goal was not met", "two goals were not met", "a test failed on the finished work", "the final check could not run".</summary>
    public static string HoldReason(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? "the final check could not run"
            : hold.TestFailed ? "a test failed on the finished work"
            : hold.Count == 1 ? "one goal was not met" : $"{Lower(Count(hold.Count))} goals were not met";
    }

    /// <summary>Frame 1's lede: "It was not added to your main code, because one goal was not met. Nothing was pushed …".</summary>
    public static string HoldLede(HoldFacts hold) => $"It was not added to your main code, because {HoldReason(hold)}. {NothingPushed}";

    /// <summary>Frame 1's panel heading: "One goal was not met", "Two goals were not met", "A test failed on the finished work".</summary>
    public static string HoldTitle(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? CheckNotRun : hold.TestFailed ? FixWaitsTestFailed : FixWaits(hold.Count);
    }

    public static string HoldWhy(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? NotRunBody
            : hold.TestFailed ? "Kodemancer adds work to your main code only when every test passes and every goal you asked for is proven. A test failed when every test ran again on the finished work, so your main code was not changed."
            : hold.Count == 1 ? "Kodemancer adds work to your main code only when every goal you asked for is proven. This one was not, so your main code was not changed."
            : "Kodemancer adds work to your main code only when every goal you asked for is proven. These were not, so your main code was not changed.";
    }

    public static string GoalsBoxHeading(int goals) => goals == 1 ? "The goal that was not met" : "The goals that were not met";

    /// <summary>Frame 2's heading: "One goal is still not met" after a fix ran; "One goal is not met" when none did.</summary>
    public static string HoldCheckTitle(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        var fixRan = hold.AutoFixFailed || hold.Rounds > 0;
        return hold.NotChecked ? CheckNotRun
            : hold.TestFailed ? (fixRan ? StillFailing : FailsDeclined)
            : fixRan ? StillNotMet(hold.Count) : NotMetDeclined(hold.Count);
    }

    /// <summary>
    /// Frame 2's body: "Kodemancer tried one fix on its own, and it did not solve it: &lt;the reviewer's words&gt;. The feature is on
    /// hold, …". After a fix the person approved, that fix is named instead; with no fix tried, only what was found.
    /// </summary>
    public static string HoldCheckBody(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        if (hold.NotChecked)
            return NotRunBody;
        var them = hold.Count > 1 || hold.TestFailed ? "them" : "it";
        var saw = hold.Unmet is [{ Saw: { Length: > 0 } words }] ? ": " + LowerStart(words.TrimEnd('.', ' ')) : string.Empty;
        var lead = hold.TestFailed ? "A test fails on the finished work, so the goals were not checked."
            : hold.Rounds > 0 ? $"The fix you approved did not solve {them}{saw}."
            : hold.AutoFixFailed && hold.FixOnItsOwn ? $"Kodemancer tried one fix on its own, and it did not solve {them}{saw}."
            : hold.AutoFixFailed ? $"One fix was tried after the final check, and it did not solve {them}{saw}."
            : $"The final check found {(hold.Count == 1 ? "it" : "them")} on the finished work{saw}.";
        return lead + " " + MainNotChanged;
    }

    // Needs you (frame 4) and the navigation card.
    public static string HoldRow(HoldFacts hold) => "A feature is on hold: " + HoldShortReason(hold);

    public static string HoldNav(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? "The final check did not run"
            : hold.TestFailed ? "A test failed"
            : hold.Count == 1 ? "A goal was not met" : $"{Count(hold.Count)} goals were not met";
    }

    public static string HoldPanelTitle(string feature, HoldFacts hold) => $"{feature} is on hold: {HoldShortReason(hold)}";

    public static string HoldCrumb(string feature) => $"{feature} › {FinalCheck}";

    public static string HoldNeedsBody(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        if (hold.NotChecked)
            return NotRunBody;
        var finished = hold.Tasks == 1 ? "The task is finished" : $"All {hold.Tasks} tasks are finished";
        var found = hold.TestFailed ? "a test failed when every test ran again on the finished work"
            : hold.Count == 1 ? "the final check found that one thing you asked for does not work yet"
            : $"the final check found that {Lower(Count(hold.Count))} things you asked for do not work yet";
        return $"{finished}, but {found}. Kodemancer did not add the feature to your main code. Plan the fix opens a conversation where the AI explains what went wrong and proposes a fix for you to approve.";
    }

    /// <summary>The Delivery tile "1 goal / left to do"; "The check" when it could not run; "1 test" when a test failed.</summary>
    public static string HoldLeft(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? TheCheck : hold.TestFailed ? "1 test" : hold.Count == 1 ? "1 goal" : $"{hold.Count} goals";
    }

    /// <summary>A fix task finished while the feature stays on hold: "finished, but the goal is still not met".</summary>
    public static string FixRowNote(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.TestFailed ? "finished, but a test still fails" : hold.Count == 1 ? "finished, but the goal is still not met" : "finished, but the goals are still not met";
    }

    public static string ReviewerSaw(string saw) => ReviewerSawPrefix + LowerStart(saw);

    private static string HoldShortReason(HoldFacts hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        return hold.NotChecked ? "the final check did not run" : HoldReason(hold);
    }

    private static string Lower(string s) => s.Length > 0 && char.IsUpper(s[0]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    /// <summary>A sentence's first letter lowered after a colon, unless it starts a name or an acronym ("GET", "CSV").</summary>
    private static string LowerStart(string s) => s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
}
