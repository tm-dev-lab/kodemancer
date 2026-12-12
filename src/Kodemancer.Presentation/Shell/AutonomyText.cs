using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-24: every word of the Autonomous consent dialog and the "Decided alone" chip, as the approved frame draws them
/// (<c>docs/design/mockups/gap2/AutonomousConsent.png</c>, NOTES "AutonomousConsent (M3-24)"), in plain words (BLUEPRINT
/// principle 10). Owner decisions: one primary "Turn on Autonomous" with Cancel, no checkbox, info and neutral tone, never red;
/// Pause lives at the top of the window (gap3). One file, so a wording review reads one place.
/// </summary>
public static class AutonomyText
{
    public const string Title = "Let this feature run on its own?";

    /// <summary>M3-15: the project-scope dialog's title, opened from Settings › How features run.</summary>
    public static string ProjectTitle(string project) => "Let features in " + project + " run on their own?";

    /// <summary>M3-15: the project-scope intro. The spending limit lives in Settings › Spending limits, not in this dialog.</summary>
    public static string ProjectIntro(string project) =>
        "Every feature of " + project + " will keep going without waiting for you, unless you switch one back to Guided on the Board. "
        + "Every change is still tested and reviewed before it reaches your project, and each decision made alone is written down. "
        + "Spending limits are set in Settings.";

    public const string WillDecide = "What Kodemancer will decide on its own";

    public const string CommandsTitle = "Run the commands it needs";
    /// <summary>
    /// M3-10 (owner, M3-26 dropped: no OS sandbox): honest about where commands run. They run as the user on this computer; the
    /// app refuses what is aimed outside the project or cannot be undone, and nothing implies the system confines them.
    /// </summary>
    public const string CommandsBody = "Commands run as you on this computer. Anything aimed outside the project, or that cannot be undone, is refused and it finds another way.";
    public const string ScopeTitle = "Change files beyond a task's plan";
    public const string ScopeBody = "Only when the reviewer approves the change.";
    public const string RewriteTitle = "Rewrite a stuck task once";
    public const string RewriteBody = "Then give it one more try.";
    public const string QuestionsTitle = "Answer its own questions";
    public const string QuestionsBody = "Always with the most careful option.";
    public const string ChecksTitle = "Refuse work that weakens your tests";
    public const string ChecksBody = "It redoes the work. Weakened tests never reach your project.";

    public const string SpendingLimit = "Spending limit";

    // The two closing lines: a bold lead, then the rest (named Runs, set from code-behind; M3-05).
    public const string StillNeedsYouLead = "It will still need you";
    public const string StillNeedsYouRest = " for a step that needs administrator rights, or a task still failing after its rewrite. That feature waits in Needs you; the next one in line starts.";
    public const string ToStopLead = "To stop,";
    public const string ToStopRest = " press Pause at the top of the window or switch back to Guided. Work in progress is kept.";

    public const string SavedWithDate = "Your answer is saved with the date.";
    public const string Cancel = "Cancel";
    public const string TurnOn = "Turn on Autonomous";

    // The limit field's plain errors.
    public const string LimitNotAnAmount = "Enter an amount in dollars, like $15.00.";

    /// <summary>The empty limit field's hint: empty is a valid answer.</summary>
    public const string LimitPlaceholder = "No limit";
    public const string LimitNotPositive = "The limit must be above $0.";

    // Git has no name or email: the answer is saved with the user's name, which Kodemancer never sets (M3-05's words).

    // Git itself could not be read (not installed, stopped): no frame, plain words and the code beside.
    public const string IdentityUnreadable = "Git could not be read, so your answer cannot be saved yet.";

    // The answer could not be saved (no frame): plain words, the code beside.
    public const string NotSaved = "Your answer could not be saved, so this feature stays Guided.";
    public const string NotWithdrawn = "Guided could not be saved, so this feature still runs on its own.";

    /// <summary>What Narrator adds to the switch's selected segment (UIA ItemStatus).</summary>
    public const string Selected = "Selected";

    /// <summary>The switch's group name for Narrator: "How this feature runs: Autonomous".</summary>
    public static string ModeName(bool autonomous) => "How this feature runs: " + (autonomous ? BoardText.Autonomous : BoardText.Guided);

    /// <summary>"Export invoices as CSV will keep going without waiting for you. …" (the frame's intro).</summary>
    public static string Intro(string feature) =>
        feature + " will keep going without waiting for you. Every change is still tested and reviewed before it reaches your project, and each decision made alone is written down.";

    /// <summary>
    /// The limit is optional (owner, 2026-12-10: no limit by default): "Optional. Leave empty for no limit; if you set one, it
    /// stops at that amount and the next feature in line starts. $4.68 is spent so far."
    /// </summary>
    public static string LimitNote(string spent) =>
        "Optional. Leave empty for no limit; if you set one, it stops at that amount and the next feature in line starts. "
        + spent + " is spent so far.";

    /// <summary>A limit at or below what is already spent would stop the feature at once.</summary>
    public static string LimitNotAboveSpent(string spent) => "The limit must be above the " + spent + " already spent.";

    /// <summary>The card's chip: "Decided alone · 2".</summary>
    public static string DecidedAlone(int count) => "Decided alone · " + count.ToString(CultureInfo.InvariantCulture);

    /// <summary>What Narrator reads for the chip: "Decided alone 2 times" / "Decided alone once".</summary>
    public static string DecidedAloneName(int count) =>
        count == 1 ? "Decided alone once" : "Decided alone " + count.ToString(CultureInfo.InvariantCulture) + " times";

    // M3-24 UI part B (gap3/AutonomousRunning): the run line's second part, said once while an Autonomous feature runs.
    public const string RunsOnItsOwn = "Runs on its own; you are asked only if it cannot go on";

    // The one Pause, in the title bar on every page (gap3/Paused inset): its three states, Narrator names and tooltips.
    public const string Pause = "Pause";
    public const string Pausing = "Pausing…";
    public const string Resume = "Resume";
    public const string PauseAll = "Pause all work";
    public const string ResumeAll = "Resume all work";
    public const string PausingName = "Pausing all work: the current step finishes first";
    public const string Shortcut = " (Ctrl+Shift+P)";

    // The paused banner on the Board and the lane's paused words (gap3/Paused).
    public const string PausedTitle = "Everything is paused";
    public const string PausedBody = "Kodemancer stopped at a safe point. Work in progress is kept, and nothing new starts until you resume. A run started from the command line also stops at its next safe point.";
    public const string PausedLine = "Paused at a safe point · nothing is lost";
    public const string WorkKept = "work kept";

    // Pause or Resume could not be saved (no frame): plain words, the code beside.
    public const string PauseNotSaved = "Pause could not be saved, so work goes on.";
    public const string ResumeNotSaved = "Resume could not be saved, so everything stays paused.";

    // The 80% notice (gap3/SpendingWarning): only on the Board, only with a limit set.
    public const string RaiseTheLimit = "Raise the limit";
    public const string GotIt = "Got it";
    public const string CloseNotice = "Close the notice";

    // The raise-the-limit flyout (gap3/SpendingWarning, the Escalations A pattern).
    public const string NewLimit = "New limit";
    public const string PlusFive = "+$5";
    public const string PlusTen = "+$10";
    public const string PlusFiveName = "Add $5 to the new limit";
    public const string PlusTenName = "Add $10 to the new limit";
    public const string RaiseNotSaved = "The new limit could not be saved.";
    public const string RaiseNotContinued = "The new limit is saved, but the feature could not be set to go on.";

    /// <summary>The flyout of the feature being built: a new consent stops the current run at its next safe point (review F-05).</summary>
    public const string RaiseWhileRunning = "The current run stops at its next safe point, and the next run uses the new limit.";

    /// <summary>The flyout of a stopped feature: it goes on next, after the feature being built (owner, gap3 recommendation 7).</summary>
    public const string RaiseWhileStopped = "It goes on next, once the feature being built is done.";

    /// <summary>
    /// Review F-02: the limit in force came with the app's start (<c>--spend-cap</c>), not with the yes to Autonomous, so a raise
    /// here could not change it. Said in the 80% notice, which then offers no raise.
    /// </summary>
    public const string LimitSetAtOpen = "This limit was set when Kodemancer was opened, so it cannot be raised here.";

    /// <summary>The same, as a part of a stopped row's reason line (its "Raise the limit" is then off).</summary>
    public const string LimitSetAtOpenShort = "the limit was set when Kodemancer was opened";

    /// <summary>M3-15: the limit in force is the project's, set in Settings › Spending limits; a raise is made there.</summary>
    public const string LimitSetInSettings = "This limit is set in Settings, under Spending limits, so it is raised there.";

    public const string LimitSetInSettingsShort = "the limit is set in Settings";

    /// <summary>M3-15 follow-up (a): the feature runs under the project's yes, whose limit covers every feature.</summary>
    public const string LimitIsProjects = "This limit belongs to the project's yes to Autonomous, so it is changed in Settings.";

    public const string LimitIsProjectsShort = "the limit is the project's, changed in Settings";

    /// <summary>The saved limit changed after the flyout opened (another window, the command line): nothing was saved.</summary>
    public const string RaiseChangedElsewhere = "The limit was changed somewhere else, so nothing was saved. Close this and open it again.";

    // A feature that stopped on its own (gap3/Parked).
    public const string StoppedTitle = "Stopped, waits for you";
    public const string StoppedCaption = "It stopped on its own and kept its work. The next feature in line started.";
    public const string StillStuck = "A task is still stuck after the AI rewrote it";
    public const string NeedsComputerStep = "A step on your computer needs you";
    public const string SeeWhatsStuck = "See what's stuck";
    public const string SetUpComputer = "Set up your computer";
    public const string WorkSoFarKept = "the work so far is kept";
    public const string LimitRaisedGoesOnNext = "Limit raised · goes on next";
    public const string AnsweredGoesOnNext = "Answered · goes on next";

    /// <summary>"Export invoices as CSV has used 80% of its $15.00 spending limit".</summary>
    public static string NoticeTitle(string feature, string limit) => feature + " has used 80% of its " + limit + " spending limit";

    /// <summary>What happens next, in one sentence (gap3/SpendingWarning).</summary>
    public static string NoticeBody(string limit) =>
        "It keeps going. If it reaches " + limit + ", it stops at a safe point, keeps its work and waits for you, and the next feature in line starts.";

    public static string RaiseTitle(string feature) => "Raise the limit for " + feature;

    /// <summary>"$12.04 spent so far. Your yes to Autonomous is saved again with the new limit and the date."</summary>
    public static string RaiseNote(string spent) =>
        spent + " spent so far. Your yes to Autonomous is saved again with the new limit and the date.";

    /// <summary>The flyout's one primary: "Raise to $20.00", or "Raise to $20.00 and continue" for a stopped feature.</summary>
    public static string RaiseTo(string limit, bool andContinue) => "Raise to " + limit + (andContinue ? " and continue" : string.Empty);

    /// <summary>Review F-02: above the app's own limit a raise would promise more than the run will use.</summary>
    public static string LimitAboveOpenLimit(string limit) => "The new limit can be at most " + limit + ", the limit set when Kodemancer was opened.";

    /// <summary>M3-15: the same when the ceiling is the project's limit in Settings.</summary>
    public static string LimitAboveSettingsLimit(string limit) => "The new limit can be at most " + limit + ", the limit set in Settings.";

    /// <summary>A stopped row's button name for Narrator: "Raise the limit for Export invoices as CSV".</summary>
    public static string ActionFor(string action, string feature) => action + " for " + feature;

    /// <summary>A raise must raise: "The new limit must be above $15.00."</summary>
    public static string LimitNotAboveCurrent(string limit) => "The new limit must be above " + limit + ".";

    /// <summary>"Stopped by its $15.00 spending limit" (or without the amount when no limit is recorded any more). M3-35: true
    /// whether the spend reached the limit or the next call was refused below it.</summary>
    public static string StoppedByLimit(string? limit) => limit is null ? "Stopped by its spending limit" : "Stopped by its " + limit + " spending limit";

    // M3-22d (gap4/DecidedAlone): the flyout the "Decided alone · N" link opens.
    public const string DecidedAloneTitle = "Decided alone";
    public const string CloseDecidedAlone = "Close";
    public const string NothingNeedsYouHere = "Nothing here needs you. Each one is also kept in the task's receipt.";
    public const string RanTheSetup = "Ran the setup:";
    public const string SetupFromPlan = "The project's setup from the plan, before the tests";
    public const string CommandNotAllowed = "A command was not allowed:";

    /// <summary>
    /// The refused command's line. The engine's reason is prose, not a code, so the cause is not repeated here (gap4 drew "it deletes
    /// files" for one command); the command itself is on the row.
    /// </summary>
    public const string RefusedWentOn = "The app refused it. The AI went on";
    public const string AnsweredItsQuestion = "Answered the AI's question:";
    public const string NoOptionFit = "None of its options could be carried out during this run, so it took the path that changes the least";
    public const string NoOptionsGiven = "It gave no options, so the AI took the path that changes the least";
    public const string AskedForFiles = "The AI asked to change files beyond the task's plan:";
    public const string ReviewerJudges = "It went on; the reviewer judges those files";
    public const string KeptFilesBeyondPlan = "Kept changes beyond the task's plan:";
    public const string ReviewerApproved = "The reviewer approved them";
    public const string RewroteTask = "Rewrote the stuck task once";
    public const string OneMoreTry = "It got one more try";
    public const string RefusedWeakerTests = "Turned down work that weakened the tests";
    public const string RedoneNotIntegrated = "The AI redid it; the weaker version never reached your project";

    /// <summary>"Answered the AI's question with the most careful option: keep TypeScript's strict checks on".</summary>
    public static string MostCarefulAnswer(string answer) => "Answered the AI's question with the most careful option: " + answer;

    /// <summary>"The other option was "turn the strict checks off"", "The other options were "a" and "b""; null with none.</summary>
    public static string? OtherOptions(IReadOnlyList<string> others) => others.Count switch
    {
        0 => null,
        1 => "The other option was “" + others[0] + "”",
        _ => "The other options were " + string.Join(", ", others.SkipLast(1).Select(Quote)) + " and " + Quote(others[^1]),
    };

    private static string Quote(string text) => "“" + text + "”";

    /// <summary>The flyout's line under its title: "Task 1 · Set up the Node.js project with TypeScript".</summary>
    public static string TaskOf(int number, string title) => "Task " + number.ToString(CultureInfo.InvariantCulture) + " · " + title;

    /// <summary>The link's Narrator name: "Decided alone once: show what was decided".</summary>
    public static string DecidedAloneOpen(int count) => DecidedAloneName(count) + ": show what was decided";

    /// <summary>The stopped lane's run line (gap4/BoardStopped): "Stopped on its own: task 1 is still stuck after the AI rewrote it".</summary>
    public static string StoppedOnItsOwnStuck(int task) =>
        "Stopped on its own: task " + task.ToString(CultureInfo.InvariantCulture) + " is still stuck after the AI rewrote it";

    /// <summary>The same for a feature that stopped without a task named (an older park record).</summary>
    public const string StoppedOnItsOwn = "Stopped on its own: a task is still stuck after the AI rewrote it";

    /// <summary>The header's count: "1 stopped".</summary>
    public static string StoppedCount(int count) => count.ToString(CultureInfo.InvariantCulture) + " stopped";
}
