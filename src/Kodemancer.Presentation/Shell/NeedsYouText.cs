using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-10: every word of the Needs you page, the command approval panel, the stuck panel and the escalation panels, as the
/// approved frames draw them (<c>docs/design/mockups/gap1/NeedsYou.png</c>, <c>ApprovalComposite.png</c>,
/// <c>Escalations.png</c>, <c>BlockedRetry.png</c>; <c>main/Board.png</c> and <c>BoardLight.png</c>), in plain words (BLUEPRINT
/// principle 10). The frames' model-written sentences ("…that fills your test database") have no source in the engine, so a
/// panel says what kind of thing waits and shows the command, the question or the finding itself. One file, so a wording review
/// reads one place.
/// </summary>
public static class NeedsYouText
{
    // The page (gap1/NeedsYou).
    public const string Title = "Needs you";
    public const string Order = "Paused work first, then the longest wait. Nothing here expires.";
    public const string NothingTitle = "Nothing needs you right now";
    public const string NothingBody = "When the AI needs an answer, a command or a decision from you, it waits here. Nothing here expires.";
    public const string Answer = "Answer";
    public const string NothingPaused = "Nothing is paused.";
    public const string WorkPausedHere = "work is paused here";
    public const string ShowDetails = "Show details";
    public const string HideDetails = "Hide details";
    public const string Copy = "Copy";
    public const string Copied = "Copied";
    public const string NotNow = "Not now";
    public const string Cancel = "Cancel";

    /// <summary>"4 things are waiting for you".</summary>
    public static string Waiting(int count) => count switch
    {
        0 => "Nothing is waiting for you",
        1 => "1 thing is waiting for you",
        _ => count.ToString(CultureInfo.InvariantCulture) + " things are waiting for you",
    };

    /// <summary>"Multi-currency totals: the AI has 2 questions about the plan." (listed, never counted).</summary>
    public static string PlanQuestions(int count) => count == 1
        ? "the AI has a question about the plan."
        : "the AI has " + count.ToString(CultureInfo.InvariantCulture) + " questions about the plan.";

    /// <summary>The Narrator line for a new item (assertive live region): "Needs you: The AI wants to run a command".</summary>
    public static string Arrived(string title) => Title + ": " + title;

    // What waits, as one plain sentence (the list row and the panel's title).
    public const string RunCommand = "The AI wants to run a command";
    public const string ChangeProtectedFile = "The AI wants to change a protected file";
    public const string HasQuestion = "The AI has a question";
    public const string WeakenedChecks = "The AI weakened your existing tests or checks";
    public const string SetUpComputer = "A step on your computer needs you";
    public const string FilesChangedOutside = "Files changed outside Kodemancer";

    /// <summary>"The AI wants to change 2 files that were not in the plan".</summary>
    public static string OutsidePlan(int files) => files switch
    {
        0 => "The AI wants to change files that were not in the plan",
        1 => "The AI wants to change 1 file that was not in the plan",
        _ => "The AI wants to change " + files.ToString(CultureInfo.InvariantCulture) + " files that were not in the plan",
    };

    /// <summary>
    /// "A feature was stopped by its $10.00 spending limit" (the list), "This feature …" (the panel). M3-35: true on both paths, never
    /// a forecast: the run parks when the spend reached the limit, or when the next call was refused below it (BudgetTracker.Check).
    /// </summary>
    public static string StoppedByLimit(string? limit, bool list) => (list ? "A feature" : "This feature")
        + (limit is null ? " was stopped by its spending limit" : " was stopped by its " + limit + " spending limit");

    /// <summary>
    /// "A task is stuck: the reviewer turned it down 3 times" (gap1/NeedsYou), on the row and the panel alike: the breadcrumb
    /// above the panel already names the task (screenshot review, round 1).
    /// </summary>
    public static string Stuck(int rejections) => rejections > 0
        ? "A task is stuck: the reviewer turned it down " + Times(rejections)
        : "A task is stuck: it cannot go on by itself";

    /// <summary>
    /// M3-22a: the stuck panel's line for a block the app caused or found in the environment (a command Autonomous mode does not
    /// run, the setup), so the person reads why before Show details; null for every other block (the reviewer's finding is shown).
    /// </summary>
    public static string? StuckBecause(string? blockCode) => blockCode switch
    {
        Core.Delivery.Setup.SetupCodes.CommandNeeded =>
            "The AI needs a command that this run does not allow, so the task stopped instead of asking again. Show details names the command and why.",
        Core.Delivery.Setup.SetupCodes.Failed => "The app could not prepare the project: a setup command failed. Show details has its output.",
        Core.Delivery.Setup.SetupCodes.MissingProgram => "A program the setup needs is not installed on this computer. Show details names it.",
        Core.Delivery.Setup.SetupCodes.ChangedFiles =>
            "The setup changed files that could not be saved with the task, so the tests did not run. Show details says why.",
        _ => null,
    };

    private static string Times(int n) => n == 1 ? "once" : n.ToString(CultureInfo.InvariantCulture) + " times";

    // The navigation card's lines (gap1/NeedsYou): "Run a command? · Export invoices as CSV".
    public const string NavCommand = "Run a command?";
    public const string NavFiles = "Change files?";
    public const string NavStuck = "A task is stuck";

    // M3-13 review round 2: a finished feature kept off the user's branch (the queue went on).
    public static string Held(string branch) => $"Your {branch} branch was not changed";

    public const string NavHeld = "Not on your branch";

    public static string HeldBody(string branch, bool notChecked) => notChecked
        ? $"The final check could not run, so this feature was kept off your {branch} branch. The work is kept on its own branch; other approved features go on. Check again on the Delivery page runs the check once more."
        : $"The final check did not prove this feature, so it was kept off your {branch} branch. The work is kept on its own branch; other approved features go on.";

    public const string HeldOpenReport = "Open the report";

    public const string HeldSeeCheck = "See the final check";
    public const string NavLimit = "Stopped by its spending limit"; // M3-35: true when parked below the limit too
    public const string NavQuestion = "A question";
    public const string NavChecks = "Weaker checks";

    /// <summary>"waiting 4 min" (a row), "waiting 2 h"; under a minute "waiting now".</summary>
    public static string WaitedShort(TimeSpan waited) => waited switch
    {
        { TotalMinutes: < 1 } => "waiting now",
        { TotalHours: < 1 } => "waiting " + ((int)waited.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min",
        { TotalDays: < 1 } => "waiting " + ((int)waited.TotalHours).ToString(CultureInfo.InvariantCulture) + " h",
        _ => "waiting " + ((int)waited.TotalDays).ToString(CultureInfo.InvariantCulture) + (waited.TotalDays < 2 ? " day" : " days"),
    };

    /// <summary>The panel's wait time (owner Q1: only the wait, no deny countdown): "waiting 0:42", "waiting 1:05:09".</summary>
    public static string WaitedClock(TimeSpan waited)
    {
        var w = waited < TimeSpan.Zero ? TimeSpan.Zero : waited;
        return "waiting " + (w.TotalHours >= 1
            ? ((int)w.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + w.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + w.Seconds.ToString("00", CultureInfo.InvariantCulture)
            : w.Minutes.ToString(CultureInfo.InvariantCulture) + ":" + w.Seconds.ToString("00", CultureInfo.InvariantCulture));
    }

    // The command approval panel (gap1/ApprovalComposite, main/Board).
    public const string TheCommand = "The command";
    public const string PausedUntilYouChoose = "Work on this task is paused until you choose. Nothing runs until you allow it.";
    public const string ProtectedAsksEveryTime = "This file is protected, so it asks every time. Work on this task is paused until you choose.";
    public const string Allow = "Allow";
    public const string AllowOnce = "Allow once";
    public const string DontAllow = "Don't allow";
    public const string MoreChoices = "More choices";
    public const string AllowThisTimeOnly = "Allow runs it this time only.";
    public const string ForThisTry = "Allow for the rest of this try";
    public const string ForThisTryBody = "The same command runs without asking until this try ends";
    public const string AlwaysAllow = "Always allow in this project";
    public const string AlwaysBody = "Saved to this project's allowed commands";
    public const string AlwaysSomeParts = "Only the parts that can be saved go to this project's allowed commands; the rest asks again";
    public const string AskedBy = "Asked by the AI working on";
    public const string WhyItAsks = "Why it asks";

    /// <summary>"It runs 2 commands in one line. Work on this task is paused until you choose."</summary>
    public static string Composite(int parts) =>
        "It runs " + parts.ToString(CultureInfo.InvariantCulture) + " commands in one line. Work on this task is paused until you choose.";

    /// <summary>Why "Always" is not offered, from the broker's code (an inline note, owner: never hover-only).</summary>
    public static string NotAlways(string? code) => "Not offered: " + code switch
    {
        "arbitrary" => "it runs scripts, which can change into anything",
        "operators" => "it joins commands or uses special characters",
        "secret" => "it contains a secret",
        "askonly" => "it reaches outside the project, so it asks every time",
        _ => "this command cannot be saved as it is",
    };

    /// <summary>A part of a composite line (Show details): "Not on the allowed list. Always can be saved."</summary>
    public static string PartNote(string reason, bool always, string? notAlways) =>
        (reason.Length == 0 ? string.Empty : Sentence(reason) + " ") + (always ? "Always can be saved." : Sentence(NotAlways(notAlways)));

    private static string Sentence(string text)
    {
        var t = text.Trim();
        if (t.Length == 0)
            return t;
        t = char.ToUpperInvariant(t[0]) + t[1..];
        return t.EndsWith('.') ? t : t + ".";
    }

    // What the broker applied (Confirm): the words follow ResolveResult.Applied and Persisted, never the button pressed
    // (LTP-078/079, M1-18b: Always on a composite line saves its eligible parts; the line itself runs for this try or once).
    public const string AllowedOnce = "Allowed this time";
    public const string AllowedForTry = "Allowed until this try ends";
    public const string AllowedAlways = "Always allowed in this project";
    public const string AlwaysNotSaved = "Allowed until this try ends: it could not be saved as always";
    public const string AlwaysNotSavedOnce = "Allowed this time only: it could not be saved as always";
    public const string PartsSavedForTry = "Some parts were saved as always; the rest is allowed until this try ends";
    public const string PartsSavedOnce = "Some parts were saved as always; the rest is allowed this time only";
    public const string NotAllowed = "Not allowed. The AI goes on without it.";

    /// <summary>The broker no longer holds the request: answered elsewhere, or the run stopped or the project closed (LTP-075 tells them apart for no one).</summary>
    public const string NoLongerWaiting = "This is no longer waiting";

    /// <summary>The answer did not reach the run (the code is behind Show details).</summary>
    public const string ApprovalFailed = "The answer did not reach the AI. Nothing changed; try again.";

    /// <summary>Show details on a failed answer: "Code: resolve_failed".</summary>
    public static string CodeLine(string code) => "Code: " + code;

    // The stuck panel (main/BoardLight, gap1/BlockedRetry).
    public const string TryAgainWithNote = "Try again with a note";
    public const string TryAgain = "Try again";
    public const string TryStronger = "Try again with a stronger AI";
    public const string ChangeTheTask = "Change the task";
    public const string EverythingKept = "Everything so far is kept.";
    public const string YourNote = "Your note for the next try";
    public const string NewTryNote = "This counts as a new try. Everything so far is kept, and the note is saved with the task.";
    public const string Tries = "Tries";
    public const string ReviewerFinding = "The reviewer's finding";
    public const string TaskFileOpened = "The task file is open in your editor. Save it, then try again: the changed task is checked before it runs.";
    public const string GoOn = "Go on";

    public const string AcceptAndDeliver = "Accept and deliver";
    public const string Answered = "Answered. It goes on when the feature runs again.";
    public const string WriteFirst = "write it first.";
    public const string NotAnswered = "The answer could not be saved. Nothing changed; try again.";

    /// <summary>"Task: Add an Export button to the invoice list" (Show details).</summary>
    public static string TaskLine(string title) => "Task: " + title;

    /// <summary>"Try 3 · Deep · claude-opus-4-5" (behind Show details).</summary>
    public static string TryLine(int number, string tier, string? model) =>
        ShellText.Join(model is null ? ["Try " + number.ToString(CultureInfo.InvariantCulture), tier] : ["Try " + number.ToString(CultureInfo.InvariantCulture), tier, model]);

    // Escalations (gap1/Escalations).
    public const string StoppedAtLimit = "Nothing more is spent until you decide.";
    public const string SpentOf = "spent of";
    public const string NewLimit = "New limit";
    public const string NotNowStays = "Not now: the feature stays stopped and nothing more is spent.";
    public const string NotWrittenYet = "Nothing is written yet.";

    /// <summary>M3-34 (gap1/Escalations B): "Allow these 2 files", "Allow this file".</summary>
    public static string AllowFiles(int files) => files switch
    {
        0 => "Allow these files",
        1 => "Allow this file",
        _ => "Allow these " + files.ToString(CultureInfo.InvariantCulture) + " files",
    };

    /// <summary>M3-34: the outcome of the grant, in place of the buttons.</summary>
    public const string AllowedForTask = "Allowed for this task. It goes on when the feature runs again.";

    /// <summary>M3-34 review F-01: the AI asked for other files since this panel was drawn; nothing was allowed.</summary>
    public const string RequestChanged = "The AI asked for different files since. Nothing was allowed; look at the new request.";

    /// <summary>M3-34: the outcome of "Don't allow".</summary>
    public const string FilesNotAllowed = "Not allowed. The AI finishes the task inside its plan.";

    /// <summary>M3-34: requested files that can never be allowed (protected settings, the app's own files, a pattern, or outside the project).</summary>
    public static string CannotAllow(IReadOnlyList<string> files) => files.Count == 1
        ? files[0] + " can't be allowed here, so it stays as it is."
        : string.Join(", ", files) + " can't be allowed here, so they stay as they are.";
    public const string WhatShouldItDo = "What should it do instead?";
    public const string SendBackWithNote = "Send back with this note";
    public const string NothingGoesToMain = "The reviewer flagged it. Nothing is added to your project until you decide.";
    public const string SendAnswer = "Send answer";
    public const string AnswerKept = "The answer goes to the AI with the task.";
    public const string YourAnswer = "Your answer";
    public const string StaysWaiting = "It stays here until you decide.";

    /// <summary>The note sent with "Don't allow": the AI is told to stay inside the task.</summary>
    public static string WithoutFilesNote(string files) => "Do not change " + files + ". Finish the task with the files it already allows.";
}
