using System.Globalization;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Fix;

/// <summary>
/// M3-33: every word of the fix conversation (gap3/HeldPlanFix frame 3, as approved) and the title bar's "Planning a fix". The
/// fix's tiles show only what was spent and the limit when one is set: never an estimate (owner, M3-33).
/// </summary>
public static class FixText
{
    public const string Eyebrow = "Fixing a feature on hold";
    public const string OpenTheReport = "Open the report";
    public const string WhatWentWrong = "Here is what went wrong, in plain words.";
    public const string ReplyLabel = "Write to the AI, or ask for a change to the fix";
    public const string ReplyPlaceholder = "For example: name the file after today's date";
    public const string Send = "Send";
    public const string PaneEyebrow = "Proposed fix · waiting for your approval";
    public const string PaneWillAppear = "The proposed fix will appear here.";
    public const string DoneWhen = "Done when";
    public const string StillWorks = "Everything that worked before still works: every earlier test passes.";
    public const string BuildsOn = "Builds on the finished work; nothing else is redone";
    public const string AfterYouApprove = "After you approve";
    public const string BuiltOnItsOwn = "It is built and tested on its own, like the other tasks.";
    public const string ProvenOrHeld = "If every goal is proven, it is added to your main code. If not, it stays on hold and you are told why.";
    public const string Details = "Show details · the test and the files it changes";
    public const string HideDetails = "Hide details";
    public const string ShowDetails = "Show details";
    public const string SpentOnFeature = "Spent on this feature";
    public const string SpendingLimit = "Spending limit";
    public const string ExtraKnowHow = "Extra know-how";
    public const string NoneNeeded = "None needed";
    public const string HowItRuns = "How it runs";
    public const string Guided = "Guided";
    public const string Autonomous = "Autonomous";
    public const string ApproveThenRuns = "You approve the fix, then it runs.";
    public const string ApproveFix = "Approve fix";
    public const string Approving = "Approving…";
    public const string AskForChanges = "Ask for changes";
    public const string Thinking = "The AI is looking at what went wrong…";
    public const string Stop = "Stop";
    public const string PlanningAFix = "Planning a fix";
    public const string ProvesWith = "Proved by: ";

    /// <summary>M3-22a: the fix task's setup, approved with the fix, after its proof: " · first prepared by: npm ci".</summary>
    public const string PreparedBy = " · first prepared by: ";
    public const string Changes = "Changes: ";
    public const string Approved = "Fix approved. It is being built now; the final check runs again when it is done.";
    public const string ApprovedQueued = "Fix approved. It is built as soon as the feature running now is finished.";
    public const string NotStarted = "The planning stopped before a fix was proposed. Nothing was changed.";
    public const string NoFix = "The AI did not propose a fix. Nothing was changed; you can ask it again.";
    public const string NotApproved = "The fix could not be approved. Nothing was changed.";
    public const string OtherFeatureActive = "Another feature is being built. Approve the fix once it is finished; nothing was changed.";
    public const string DraftChanged = "The proposed fix changed since you read it. Read it again, then approve; nothing was changed.";
    public const string OverLimit = "Planning the fix reached this feature's spending limit, so it stopped. Nothing was changed; raise the limit in Settings to plan it.";
    public const string SpendUnknown = "What this feature has spent could not be read, so its spending limit cannot be kept. Nothing was planned or changed.";
    public const string NoService = "No AI service is ready to plan. Add one in Settings, then plan the fix again.";
    public const string TryAgain = "Plan the fix again";
    public const string NotHeld = "This feature is not on hold any more, so there is nothing to fix here.";
    public const string NotReadable = "The fix could not be shown. Nothing was changed.";
    public const string YouAsked = "You asked: ";

    /// <summary>"Fixing: Export invoices as CSV — 1 goal not met: The invoice list's …".</summary>
    public static string Context(string feature, IReadOnlyList<string> goals, bool testFailed)
    {
        ArgumentNullException.ThrowIfNull(goals);
        if (testFailed || goals.Count == 0)
            return $"Fixing: {feature} — a test failed on the finished work";
        return $"Fixing: {feature} — {goals.Count.ToString(CultureInfo.InvariantCulture)} {(goals.Count == 1 ? "goal" : "goals")} not met: {string.Join(" · ", goals)}";
    }

    /// <summary>"The reviewer saw: the button opens the file in a new tab; it is never downloaded."</summary>
    public static string ReviewerSaw(string saw) => "The reviewer saw: " + saw;

    /// <summary>"The fix is on the right: one task. Nothing changes until you approve it."</summary>
    public static string OnTheRight(int tasks) =>
        $"The fix is on the right: {(tasks == 1 ? "one task" : Words(tasks) + " tasks")}. Nothing changes until you approve it.";

    /// <summary>"Task" over one row, "Tasks" over several.</summary>
    public static string TasksHeading(int tasks) => tasks == 1 ? "Task" : "Tasks";

    public static string TasksCaption(int tasks) => tasks == 1 ? "proven by its own test" : "each proven by its own test";

    /// <summary>"The final check runs again on all 3 goals."; one goal: "on the goal".</summary>
    public static string CheckRunsAgain(int goals) => goals == 1 ? "The final check runs again on the goal." : $"The final check runs again on all {goals.ToString(CultureInfo.InvariantCulture)} goals.";

    /// <summary>"Planning the fix has cost $0.21 so far".</summary>
    public static string PlanningCost(decimal usd) => $"Planning the fix has cost {ShellText.Usd(usd)} so far";

    public static string Usd(decimal usd) => ShellText.Usd(usd);

    public static string Code(string code) => "Code: " + code;

    private static string Words(int n) => n switch
    {
        2 => "two",
        3 => "three",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };
}
