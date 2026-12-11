namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13 review round 1: the words that depend on a count, on the feature's own branch (never a hard-coded "main"), on a failed
/// test the reviewer never got to judge (F-01), and on a feature the final check did not prove, which stays off the user's
/// branch (held, gap2/StatesB as approved). Plain words; the codes stay behind Show details.
/// </summary>
public static partial class FinishText
{
    /// <summary>"One goal was not met", "2 goals were not met".</summary>
    public static string FixWaits(int goals) => goals == 1 ? "One goal was not met" : $"{Count(goals)} goals were not met";

    public const string FixWaitsTestFailed = "A test failed on the finished work";

    public static string FixingByItselfBody(int goals, bool testFailed) =>
        $"{Lead(goals, testFailed)}, so it made one fix task and started it. You don't need to do anything.";

    public static string FixingAfterYouBody(int goals, bool testFailed) => $"{Lead(goals, testFailed)}. You chose to run the fix task, and it has started.";

    /// <summary>The Supervised inset's body when a test failed rather than a goal.</summary>
    public const string FixWaitsTestBody = "Kodemancer made one fix task for the failing test. In Supervised mode the fix waits for you.";

    /// <summary>"Done when the tests of “Add an Export button” pass on the finished work. Every earlier test must still pass."</summary>
    public static string DoneWhenTestsPass(string? task) => task is null
        ? DoneWhenPrefix + "every test passes on the finished work."
        : $"{DoneWhenPrefix}the tests of “{task}” pass on the finished work. Every earlier test must still pass.";

    /// <summary>gap2/StatesB's second failure, counted: "One goal is still not met", "2 goals are still not met".</summary>
    public static string StillNotMet(int goals) => goals == 1 ? "One goal is still not met" : $"{Count(goals)} goals are still not met";

    public static string NotMetDeclined(int goals) => goals == 1 ? "One goal is not met" : $"{Count(goals)} goals are not met";

    /// <summary>A test still failed after the fix: the goals were never judged.</summary>
    public const string StillFailing = "A test still fails on the finished work";

    public const string FailsDeclined = "A test fails on the finished work";

    public const string AllMetGoingOn = "Kodemancer is adding the feature to your project."; // M3-35 (B19)

    public const string PuttingInProject = "Adding the feature to your project"; // M3-35 (B19)

    /// <summary>The Putting card's middle step.</summary>
    public const string StepMoving = "Adding it to your project"; // M3-35 (B19)

    // F-01: goals that were never judged, because a test failed first (the reviewer runs only after every test passes).
    public const string NotCheckedWord = "Not checked";
    public const string NotCheckedNote = "Not checked: a test failed first, so the reviewer did not judge this goal.";
    public const string NotCheckedNoteNoRun = "Not checked: the final check could not run.";
    public const string TestFailedBadge = "A test failed";
    public const string GoalsNotChecked = "goals not checked: a test failed first";
    public const string GoalsNotCheckedNoRun = "goals not checked: the check could not run";
    public const string GoalsCaptionTestFailed = CheckedAgain + " · not judged, a test failed first";
    public const string GoalsCaptionNotRun = "not checked: the final check could not run";

    public const string RowNotRun = "not run";

    // Held: the final check did not prove the feature (or could not run), so the user's branch was not changed.
    public static string NotOnYourBranch(string feature, string branch) => $"{feature} was not put on your {branch} branch";

    // M3-36: plain words on the main path: no branch name and no "bring it in yourself" (the branch stays behind Show details).
    public const string HeldTitle = "The feature was not added to your project";

    public static string HeldBody(bool notChecked) => notChecked
        ? "The final check could not run, so Kodemancer did not add the feature to your project. The finished work is kept safe; Check again runs the final check once more."
        : "The final check did not prove the feature, so Kodemancer did not add it to your project. The finished work is kept safe.";

    public static string HeldAction(bool notChecked) => notChecked ? "Check again." : "Plan the fix to finish it.";

    /// <summary>M3-33: the report's event, in the held frames' words ("On hold: not added to your main code").</summary>
    public const string HeldEvent = "On hold: not added to your main code";

    public static string HeldEventSub(bool notChecked) => notChecked ? "the final check could not run" : "the final check did not prove it";

    /// <summary>M3-33: no command any more; Plan the fix (or Check again) is on the Delivery page.</summary>
    public static string HeldWorth(bool notChecked) => notChecked
        ? "The feature is on hold and not in your main code: the final check could not run. Check again on the Delivery page runs it once more."
        : "The feature is on hold and not in your main code: the final check did not prove it. Plan the fix on the Delivery page to fix what is missing.";

    public const string HeldShort = "on hold: not proven";

    public const string CopyFailed = "The command could not be copied. Select it and copy it by hand.";
    public const string FolderGone = "That folder is not there any more. Nothing was changed.";

    private static string Lead(int goals, bool testFailed) => testFailed ? "A test failed on the finished work" : FixWaits(goals);

    private static string Count(int n) => n switch
    {
        2 => "Two",
        3 => "Three",
        4 => "Four",
        5 => "Five",
        _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    // M3-13 review F-05: no final check (no overall goals, or a feature finished without one). Said plainly, never as a rerun.
    public const string NoGoalsTitle = "No final check for this feature";

    public const string NoGoalsBody = "The plan has no overall goals, so there is nothing to check on the finished work. Each task's own tests and review still ran.";

    public const string NoCheckTitle = "No final check ran";

    public const string NoCheckNote = "No final check ran on the finished work.";

    public const string NoCheckBody = "This feature finished without a final check of its overall goals, so they are not proven. Each task's own tests and review still ran.";

    public static string NoCheckLede(bool noGoals) => noGoals ? "No final check: the plan has no overall goals." : "No final check ran, so the overall goals are not proven.";

    public static string NoCheckHeadline(string feature, bool onBranch, string branch) => onBranch
        ? $"{feature} is finished and in your project, without a final check"
        : $"{feature} is finished without a final check and was not added to your project yet";

    // Review round 2: Check again on a feature whose final check could not run runs that check once more (the app's run).
    public const string FinalAgainStarted = "The final check is running again. The feature goes on your branch only if it passes.";

    public const string FinalAgainNotStarted = "The final check did not start. Add your name and email first: Check again asks for them.";
    public const string FinalAgainRefused = "The final check could not start again. Nothing was changed.";

    // M3-36: Check again after the project moved on: the app brings the project's new work in and checks again.
    public const string CatchUpStarted = "Kodemancer is checking the feature again. It is added to your project only if the check passes.";

    public const string CatchUpRefused = "Kodemancer could not start again. Nothing was changed.";
}
