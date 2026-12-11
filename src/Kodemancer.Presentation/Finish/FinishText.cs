using System.Globalization;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13: every word of the Final check (<c>docs/design/mockups/main/FinalCheck.png</c>), Delivery (<c>main/Handoff.png</c>)
/// and the final report (<c>gap2/FinalReport.png</c>), their states (<c>gap2/StatesB.png</c>) and, behind "Show details", what
/// the approved frames 7 and 8 (<c>7-final-verification.png</c>, <c>8-delivery.png</c>) put on the main path. Plain words
/// (principle 10): codes, ids, SHAs and commands only behind details. The Supervised choices of the fix task use M3-10's words.
/// </summary>
public static partial class FinishText
{
    public const string ReviewCrumb = "Review";
    public const string ShowDetails = "Show details";
    public const string HideDetails = "Hide details";
    public const string TryAgain = "Try again";
    public const string OpenTheBoard = "Open the board";

    // Final check (main/FinalCheck).
    public const string FinalCheck = "Final check";
    public const string WhatYouAskedFor = "What you asked for";
    public const string CheckedAgain = "checked again on the finished work";
    public const string NotMetPrefix = "Not met: ";
    public const string NotProvenPrefix = "Not proven: ";
    public const string NotProvenBody = "the reviewer's evidence did not hold, so this goal is not counted as met.";
    public const string NotMetNoReason = "Not met on the finished work.";
    public const string CheckDetails = "Show details · each test, the reviewer and the files it looked at";
    public const string FixingByItself = "Kodemancer is fixing it by itself";
    public const string FixingAfterYou = "Kodemancer is fixing it";
    public const string FixWaitsBody = "Kodemancer made one fix task for it. In Supervised mode the fix waits for you.";
    public const string FixRule = "If the check fails again, the feature finishes and the report says what is missing. No more fixes are made on their own.";
    public const string WatchOnBoard = "Watch it on the board";
    public const string DoneWhenPrefix = "Done when ";
    public const string FixDetails = "Show details";
    public const string ConfirmedAutomatically = "Fix confirmed automatically";
    public const string ConfirmedByYou = "Fix confirmed by you";
    public const string SupervisedInset = "Only in Supervised mode: the fix task waits for you";
    public const string AllMetTitle = "Everything you asked for is there";
    public const string AllMetDone = "The feature is finished.";
    public const string OpenTheDelivery = "Open the delivery";
    public const string OpenTheReport = "Open the report";

    // States (gap2/StatesB, column 7).
    public const string StartsWhenFinished = "Starts when every task is finished";
    public const string RunningEveryTest = "Running every test again";
    public const string WaitingToRun = "Every test runs again when the feature goes on";
    public const string ReviewerChecks = "A second AI is checking what you asked for";
    public const string CheckNotRun = "The final check could not run";
    public const string FeatureNotShown = "This feature could not be shown";
    public const string FeatureNotShownBody = "Its files could not be read. Nothing was changed; the work is kept.";

    // Delivery (main/Handoff).
    public const string Delivery = "Delivery";
    public const string Proven = "Proven";
    public const string NothingPushed = "Nothing was pushed to GitHub or any other server.";
    public const string TasksFinished = "tasks finished";
    public const string GoalsMet = "goals met";
    public const string Nothing = "Nothing";
    public const string LeftToDo = "left to do";
    public const string CommitsDetails = "Show details · commits and branches";
    public const string SafeOnItsBranch = "The delivered work is safe on its own branch. Nothing in your project folder was changed.";
    public const string CheckAgain = "Check again";
    public const string Checking = "Checking…";
    public const string OpenFolder = "Open folder";
    public const string CommandDetails = "Show details · a command to do it yourself";
    public const string Copy = "Copy";
    public const string Copied = "Copied";
    public const string StillInTheWay = "Still in the way. Nothing was changed.";
    public const string CheckFailed = "The check could not run. Nothing was changed.";
    public const string NotDeliveredYet = "Not delivered yet";
    /// <summary>M3-35 review: the saved report's own heading over the models with no price.</summary>
    public const string NoPriceHeading = "Models with no price";

    public const string NotDeliveredYetBody = "The feature is added to your project after the final check passes."; // M3-35: the push sentence is in the report only
    public const string StepNothingInTheWay = "No unsaved changes in the way";
    public const string StepUpdatingFiles = "Updating your files";
    /// <summary>M3-35: under the Putting card's steps; no time is guessed.</summary>
    public const string InProgress = "In progress";

    // M3-38 (gap3/GitName): the delivery waiting for the person's name and email, and once they are saved.
    public static string PuttingIntoProject(string title) => $"Putting {title} into your project";

    public const string CheckedNothingPushed = "Every task is finished and checked. Nothing is pushed to GitHub or any other server.";
    public const string StepGoalsMet = "Every goal you asked for is met";
    public const string StepSaving = "Saving the finished work on this computer";
    public const string StepWaitingForIdentity = "Waiting for your name and email";
    public const string StepSaved = "The finished work is saved on this computer";

    public static string SignedAs(string name) => $"Signed as {name}";

    public const string StepPutting = "Putting it into your project";
    public const string RunItIn = "Run it in";

    // Final report (gap2/FinalReport).
    public const string FinalReport = "Final report";
    public const string BackToBoard = "Back to the board";
    public const string SaveAsFile = "Save as a file";
    public const string ReportSaved = "Saved in your project folder";
    public const string WorthKnowing = "Worth knowing";
    public const string NothingWaiting = "Nothing is waiting for you on this feature.";
    public const string LeftAsItWasWorth = "The finished work is not in your project yet: the Delivery page says why and what to do.";
    public const string NextOnItsOwn = "Let the next feature run on its own?";
    public const string NextOnItsOwnBody = "In Autonomous mode Kodemancer makes the small decisions itself and asks only for what it cannot do alone. Every decision is still tested and written down.";
    public const string TryAutonomous = "Try Autonomous";
    public const string HowItWent = "How it went";
    public const string ReportDetails = "Show details · each task, its tests, commits and the AI models used";
    public const string ReportBodyProven = "Every task passed its tests, run by Kodemancer itself, and a second AI reviewed each change. Nothing was pushed to GitHub or any other server.";
    public const string FromPlanToDelivery = "from plan to delivery";
    public const string YouApprovedPlan = "You approved the plan";
    public const string FinalCheckFoundGap = "The final check found a gap";
    public const string FixedByItself = "fixed it by itself";
    public const string FixedAfterYou = "fixed after you chose to";
    public const string NotFixed = "not fixed: the report says what is missing";
    public const string DeliveredEvent = "Delivered";
    public const string ReportNotSaved = "The report could not be saved.";
    public const string TasksHeading = "Tasks";
    public const string FixTaskTitle = "Fix what was not met";
    public const string TestsRunAgain = "Tests run again on the finished work";
    public const string ReportPathLabel = "Report file";

    public static string Usd(decimal usd) => ShellText.Usd(usd);

    public static string Sha(string sha) => sha.Length > 7 ? sha[..7] : sha;

    /// <summary>"Review › Export invoices as CSV · all 5 tasks finished".</summary>
    public static string CheckCrumb(string feature, int tasks) => $"{ReviewCrumb} › {feature} · all {tasks} tasks finished";

    /// <summary>"1 of 3 goals not met" (the badge), "3 of 3 goals met".</summary>
    public static string GoalsBadge(int notMet, int total) => notMet > 0 ? $"{notMet} of {total} goals not met" : $"{total} of {total} goals met";

    /// <summary>"checked again on the finished work · 2 of 3 met".</summary>
    public static string GoalsCaption(int met, int total) => $"{CheckedAgain} · {met} of {total} met";

    /// <summary>"The tests of all 5 tasks passed again on the finished work."</summary>
    public static string TestsPassedAgain(int tasks) => tasks == 1 ? "The tests of the task passed again on the finished work." : $"The tests of all {tasks} tasks passed again on the finished work.";

    /// <summary>"A test failed again on the finished work: the tests of Add an Export button."</summary>
    public static string TestsFailedAgain(string? task) => task is null ? "A test failed on the finished work." : $"A test failed on the finished work: the tests of “{task}”.";

    /// <summary>"3 of 5 tasks are done. Then Kodemancer runs every test again on the finished work."</summary>
    public static string StartsWhenBody(int done, int total) => $"{done} of {total} tasks are done. Then Kodemancer runs every test again on the finished work.";

    /// <summary>"2 of 5".</summary>
    public static string Progress(int done, int total) => $"{done} of {total}";

    /// <summary>The fix task's state on its card: "Building · first try", "Delivered".</summary>
    public static string FixStatus(string word, int tries) => tries <= 1 ? word + " · first try" : $"{word} · try {tries}";

    /// <summary>gap2/StatesB as approved: "The fix did not solve it, so Kodemancer stopped. Your main branch was not changed; the work is kept."</summary>
    public static string StillNotMetBody(bool onMain, string branch) => onMain
        ? $"The fix did not solve it, so the feature was finished with what is missing reported. It is on your {branch} branch (it was put there before Kodemancer held unproven work back); the report says what is missing."
        : $"The fix did not solve it, so Kodemancer stopped. Your {branch} branch was not changed; the work is kept.";

    public static string DeclinedBody(bool onMain, string branch) => onMain
        ? $"You chose to finish the feature without the fix. It is on your {branch} branch; the report says what is missing."
        : $"You chose to finish the feature without the fix. Your {branch} branch was not changed; the work is kept.";

    public static string CheckNotRunBody(bool onMain, string branch) => onMain
        ? "The feature was finished without it and is in your project. The report says the check did not run."
        : "So Kodemancer did not add the feature to your project. The work is kept; Check again on the Delivery page runs the check once more.";

    // Delivery headlines and tiles.
    // M3-35 (B19): "your project", never a hard-coded or named branch; the branch name stays behind Show details.
    public static string InYourProject(string feature) => $"{feature} is in your project";

    /// <summary>M3-35: the checked-out files were updated as well (the push sentence lives only in the report).</summary>
    public const string FolderUpdated = "Your project folder already shows the new work.";

    public static string IsFinished(string feature) => $"{feature} is finished";

    public static string OfTotal(int done, int total) => $"{done} of {total}";

    /// <summary>"spent, limit $15.00", "spent".</summary>
    public static string SpentCaption(decimal? cap) => cap is { } c ? "spent, limit " + Usd(c) : "spent";

    public const string SpendUnknown = "Not known";
    public const string SpendUnknownCaption = "spent: the spend log could not be read";

    /// <summary>"finished 10 Dec, 16:42".</summary>
    public static string FinishedAt(string feature, DateTimeOffset at) =>
        $"{feature} · finished {at.ToString("d MMM, HH:mm", CultureInfo.InvariantCulture)}";

    public static string FinishedToday(string feature, DateTimeOffset at) =>
        $"{ReviewCrumb} › {feature} · finished today at {at.ToString("HH:mm", CultureInfo.InvariantCulture)}";

    public static string Time(DateTimeOffset at) => at.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"2 h 14 min", "38 min".</summary>
    public static string Duration(TimeSpan span) => span.TotalHours >= 1
        ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{Math.Max(0, (int)span.TotalMinutes)} min";

    public static string TasksCount(int n) => n == 1 ? "1 task" : $"{n} tasks";

    public static string Retried(int n) => n == 1 ? "One task needed another try" : $"{n} tasks needed another try";

    public const string RetriedSub = "the reviewer turned a try down";

    /// <summary>"The headline": what happened, in one sentence (gap2/FinalReport).</summary>
    public static string ReportHeadline(string feature, bool allMet, bool onMain, bool held, string branch) => (allMet, onMain) switch
    {
        (true, true) => $"{feature} is done and in your project",
        (true, false) => $"{feature} is done but was not added to your project yet",
        (false, true) => $"{feature} is finished with something missing, and in your project",
        _ when held => $"{feature} is finished but not proven; your {branch} branch was not changed",
        _ => $"{feature} is finished with something missing and was not added to your project yet",
    };

    public static string NextInLine(string feature) => $"Next in line: {feature} has started.";

    public static string NotProvenNote(string goal) => $"Not proven on the finished work: {goal}";

    // Details (frames 7 and 8 as approved, behind "Show details").
    public static string RerunOn(string branch, string sha, int passed, int total) => $"on {branch} at {Sha(sha)} · {passed} of {total} passed";

    public static string Exit(int? code, bool timedOut) => timedOut ? "timed out" : code is { } c ? "exit " + c.ToString(CultureInfo.InvariantCulture) : "did not start";

    public static string Seconds(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";

    public static string ReviewedBy(string model) => "Judged by " + model;

    public static string FixCardDetail(string taskId, string tier) => $"{taskId} · {tier}";

    // M3-35 (B17): plain words, no "scope", "proof" or task id.
    public static string FixScope(IReadOnlyList<string> scope) => "It may change: " + string.Join(", ", scope);

    public static string FixProof(int tasks) => $"It is checked like the rest: the tests of all {tasks} tasks run again, then this check once more. A feature gets at most one fix, run as planned.";

    public static string ConfirmedLine(bool automatically) => automatically
        ? "Guided and Autonomous run the fix once, by themselves. The report records it."
        : "You confirmed the fix. The report records it.";

    public static string MainAdvanced(string branch, string tip, string? from) =>
        from is null ? $"{branch} advanced to {Sha(tip)}" : $"{branch} advanced to {Sha(tip)} (fast-forward from {Sha(from)})";

    public static string WorkOnBranch(string branch) => "The finished work is on " + branch;

    public static string Tries(int n) => n == 1 ? "1 try" : $"{n} tries";

    public static string Code(string code) => "Code: " + code;

    public const string WaitsForYou = "Waits for you";

    /// <summary>The fix card's "Done when …" (main/FinalCheck): the unmet goals, then the earlier tests.</summary>
    public static string DoneWhen(string goals) => DoneWhenPrefix + goals.TrimEnd('.') + ". Every earlier test must still pass.";

    /// <summary>What Narrator reads before a goal: "Met", "Not met", "Not proven".</summary>
    public static string GoalWord(GoalTone tone) => tone switch
    {
        GoalTone.Met => "Met",
        GoalTone.NotMet => "Not met",
        GoalTone.NotChecked => NotCheckedWord,
        _ => "Not proven",
    };

    /// <summary>What Narrator reads after a rerun step: "passed", "failed", "running", "waiting".</summary>
    public static string RowWord(RowState state) => state switch
    {
        RowState.Passed => "passed",
        RowState.Failed => "failed",
        RowState.Running => "running",
        RowState.NotRun => RowNotRun,
        _ => "waiting",
    };

    /// <summary>The fix task's state in the card's words.</summary>
    public static string StatusWord(Core.Delivery.DeliveryTaskStatus? status) => status switch
    {
        Core.Delivery.DeliveryTaskStatus.InReview => "Reviewing",
        Core.Delivery.DeliveryTaskStatus.Approved or Core.Delivery.DeliveryTaskStatus.Integrating => "Being added",
        Core.Delivery.DeliveryTaskStatus.Done => "Done",
        Core.Delivery.DeliveryTaskStatus.Blocked => "Stuck",
        Core.Delivery.DeliveryTaskStatus.NeedsYou => WaitsForYou,
        Core.Delivery.DeliveryTaskStatus.InProgress or Core.Delivery.DeliveryTaskStatus.ChangesRequested => "Building",
        _ => "Starting",
    };

    // M3-35 (owner: the app abstracts Git away): the Board's last-delivered line says "your project", never a branch or commit.
    public const string AddedToYourProject = "added to your project";
    public const string NotAddedYet = "not added to your project yet";

    public const string DeliveredWord = "delivered";
    public const string NotDeliveredWord = "not delivered";
}
