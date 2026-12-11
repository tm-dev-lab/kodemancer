using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-11: the words of the host-setup page (gap1/HostSetupCopy, which supersedes frame 6). Plain words: no task id, tier, model
/// or code on the main path (Simple first); those are behind Show details.
/// </summary>
public static class HostSetupText
{
    public const string PageTitle = "Set up your computer";

    public const string SetupDone = "Setup done";

    public const string Copy = "Copy";

    public const string Copied = "Copied";

    public const string Done = "Done";

    public const string NotDoneYet = "Not done yet";

    public const string Checking = "Checking…";

    public const string WaitingForYou = "Waiting for you";

    /// <summary>The page's plain promise (gap1): nobody but the user runs these, and only this task waits.</summary>
    public const string NeverElevated =
        "Kodemancer never runs anything as administrator, so you run these yourself. Only this task waits; nothing is counted against it.";

    public const string ForEveryone = "For everyone on this computer · needs administrator";

    public const string ForYou = "For your user account only";

    public const string ShowDetails = "Show details · what failed and where it came from";

    public const string HideDetails = "Hide details";

    public const string WhereItCameFrom = "Where the need came from";

    public const string HowItChecks = "How Kodemancer checks it, without administrator rights";

    public const string HowToDoIt = "How to do it";

    public const string StepOpen = "Open a terminal as administrator";

    public const string StepOpenHint = "Windows asks you to allow it.";

    public const string OpenTerminal = "Open administrator terminal";

    public const string StepRun = "Run the commands one at a time";

    public const string StepRunHint = "Open the commands on the left. Copy one, paste it with Ctrl+V, read it, then press Enter.";

    public const string StepRunOneHint = "Open the command on the left. Copy it, paste it with Ctrl+V, read it, then press Enter.";

    public const string StepRunOne = "Run the command";

    public const string StepBack = "Come back and press Setup done";

    public const string StepBackHint = "Kodemancer checks the change and the task continues where it stopped.";

    /// <summary>M3-01b's multi-line paste risk: a right-click paste types the text, so a line break is an Enter.</summary>
    public const string PasteWarning = "Paste with Ctrl+V, not a right-click: a right-click can run a command before you read it.";

    public const string CantChange = "Can't change this computer?";

    public const string ChangeTaskInstead = "Change the task instead";

    public const string TryAgainWithNote = "Try again with a note";

    public const string NoteLabel = "A note for the next try";

    public const string NoteHint = "This counts as a new try. Everything so far is kept.";

    public const string TryAgain = "Try again";

    public const string Cancel = "Cancel";

    public const string TaskFileOpened =
        "The task file is open in your editor. Save it, then try again with a note: the changed task is checked before it runs.";

    public const string Resumed = "Done. The task goes on where it stopped; nothing was counted.";

    public const string Gone = "This step no longer waits for you.";

    public const string BackToBoard = "Back to the Board";

    public const string CheckCannotRun =
        "Kodemancer cannot run this check: the way it checks held a secret, so it was not kept. Change the task, or try again with a note.";

    public const string CheckDidNotRun = "The check did not run. Press Setup done again in a moment.";

    public const string TerminalDidNotOpen = "The administrator terminal did not open. You can open Windows PowerShell as administrator yourself.";

    public const string OutputLabel = "What the check printed";

    /// <summary>M3-35 (B3): the raw output of a check that still fails is behind this disclosure.</summary>
    public const string ShowOutput = "Show details · what the check printed";

    /// <summary>M3-35 (B3): the need comes first in plain words; the commands are folded behind this disclosure.</summary>
    public static string ShowCommands(int commands) => commands == 1
        ? "Show the command to run"
        : "Show the " + commands.ToString(CultureInfo.InvariantCulture) + " commands to run";

    /// <summary>"This task needs 4 changes to your computer" (one command is one change, as the request lists them).</summary>
    public static string Heading(int commands) => commands == 1
        ? "This task needs a change to your computer"
        : "This task needs " + commands.ToString(CultureInfo.InvariantCulture) + " changes to your computer";

    /// <summary>"Checked again at 14:31: the change is still missing. Run it, then press Setup done again."</summary>
    public static string StillMissing(DateTimeOffset at, int commands) =>
        "Checked again at " + at.ToString("HH:mm", CultureInfo.InvariantCulture) + ": the change is still missing. "
        + (commands == 1 ? "Run the command" : "Run the commands") + ", then press Setup done again.";

    /// <summary>"Command 2 of 4" (what Narrator reads before the command's text).</summary>
    public static string CommandName(int number, int count) =>
        "Command " + number.ToString(CultureInfo.InvariantCulture) + " of " + count.ToString(CultureInfo.InvariantCulture);

    /// <summary>"Copy command 2" (the Copy button's name for Narrator).</summary>
    public static string CopyName(int number) => "Copy command " + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Show details: "Try 1 waits here. It goes on where it stopped; nothing is counted."</summary>
    public static string AttemptLine(int attempt) => attempt <= 0
        ? "The task goes on where it stopped; nothing is counted."
        : "Try " + attempt.ToString(CultureInfo.InvariantCulture) + " waits here. It goes on where it stopped; nothing is counted.";

    /// <summary>Show details: "Task file: T01.md".</summary>
    public static string TaskLine(string taskTitle) => "Task: " + taskTitle;

    /// <summary>The Needs-you panel's line under its sentence: what is needed, as the AI wrote it.</summary>
    public static string NeedLine(string what) => "Needed: " + what.TrimEnd('.') + ". Only this task waits; nothing is counted against it.";
}
