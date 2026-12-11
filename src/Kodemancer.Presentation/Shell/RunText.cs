using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-28: every word about a run the app hosts: the title bar chip's states while it starts or stops, a run from the command
/// line, a run that could not start, and the close-while-running dialog (<c>gap1/CloseRunning</c>, approved). Plain words
/// (principle 10); codes and details sit behind "Show details".
/// </summary>
public static class RunText
{
    // Title bar chip (main/Board's chip vocabulary).
    public const string Starting = "Starting…";
    public const string Stopping = "Finishing the current step…";
    public const string CouldNotStart = "Couldn't start";

    /// <summary>The lane's running line while a command waits for an answer in the app (frame 2).</summary>
    public const string WaitingForCommand = "Waiting for you: a command";

    /// <summary>The lane's running line's second part when the command line holds the run (M2-29: the app starts no second one).</summary>
    public const string FromCommandLine = "Running from another window";

    // The Board's line when something can go on (owner: opening a project never starts spending by itself).
    public const string Continue = "Continue";

    /// <summary>The Continue line: the active feature left part-way (its title), else an approved feature in line.</summary>
    public static string ReadyToGoOn(string? activeTitle) => activeTitle is { Length: > 0 } title
        ? title + " is ready to go on where it stopped. Nothing runs until you continue."
        : "An approved feature is ready to start. Nothing runs until you continue.";

    // The Board's line when a run could not start (premium bar 3: what happened and one next action).
    public const string TryAgain = "Try again";

    /// <summary>The plain reason a run could not start, from its code (the code itself is shown beside, behind the details).</summary>
    public static string NotStarted(string code) => code switch
    {
        SessionCodes.NotReady => "Building could not start: an AI service is not ready. Check Settings, then try again.",
        SessionCodes.Faulted => "Something went wrong in Kodemancer while building. The work so far is kept; try again.",
        DeliveryCodes.IoError => "Building could not start: a project file could not be read or written. Try again.",
        Hosting.ProjectSettingsStore.Unreadable => "Building could not start: this project's settings could not be read. Open Settings to fix them.",
        Hosting.ProjectSettingsStore.LimitsLostCode => LimitsLost,
        _ => "Building could not start. The work so far is kept; try again.",
    };

    /// <summary>M3-36 review F-01: the spending-limit question when a damaged limits file lost a limit (code behind the details).</summary>
    public const string LimitsLost = "Your spending limits file was damaged. Set your limits again in Settings to go on.";

    /// <summary>Whether a stopped run's code is the command line (or another window) holding the project, not a failure.</summary>
    public static bool IsElsewhere(string code) => SessionCodes.IsRefusal(code);

    /// <summary>The codes a run ends with on purpose (a pause, a mode switched back to Guided), never shown as a failure.</summary>
    public static bool IsQuiet(string code) => code is RunnerCodes.Cancelled or Core.Delivery.Autonomy.AutonomyCodes.Paused or Core.Delivery.Autonomy.AutonomyCodes.Withdrawn;

    // The close-while-running dialog (gap1/CloseRunning).
    public const string CloseTitle = "Kodemancer is still working. Close it anyway?";
    public const string CloseKept = "Work so far is kept";
    public const string CloseKeptBody = "Changes and money spent stay recorded.";
    public const string CloseReopen = "Continue when you open the project again";
    public const string CloseReopenBody = "The task goes on where it stopped. It does not count as a new try.";
    public const string CloseRefused = "A command waiting for your answer will be refused.";
    public const string CloseShowDetails = "Show details · how it stops and what happens to a waiting question";
    public const string CloseHideDetails = "Hide details";
    public const string CloseDetails = "A step that is adding work to your project is never cut halfway. Work in progress is saved, and it continues where it stopped the next time you open the project. A command waiting for approval is refused.";
    public const string KeepWorking = "Keep working";
    public const string CloseWhenSafe = "Close when safe";

    // The dialog after "Close when safe", until the work stops (the frame's inset).
    public const string Finishing = "Finishing the current step…";
    public const string StepNothingNew = "Nothing new is started";
    public const string StepWaitAi = "Waiting for the AI to finish its current step";
    public const string StepSave = "Save everything";
    public const string ClosesByItself = "The window closes by itself when this is done.";

    /// <summary>"Export invoices as CSV is being built, and work only happens while Kodemancer is open. If you close, …"</summary>
    public static string CloseBody(string? feature) =>
        (feature is { Length: > 0 } f ? f + " is being built" : "A feature is being built")
        + ", and work only happens while Kodemancer is open. If you close, it finishes the current step, saves everything, and then closes. Nothing is lost.";
}
