using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22d (gap4/StuckPanel): the stuck panel's words. One plain sentence says why the task stopped, chosen only from codes and
/// recorded facts, never from the output's text (the person's console may not be in English); then what the AI said last, the
/// question the app answered alone, and where it failed with the real failure line. Replaces M3-22a's interim sentences.
/// </summary>
public static partial class NeedsYouText
{
    // The reason, one per stop cause (gap4/StuckPanel: "Its tests could not run, because the project's tools were never installed.").
    public const string CommandNotAllowedReason = "The AI needed a command that this run does not allow, so the task stopped instead of asking again.";
    public const string SetupFailedReason = "The app could not prepare the project: a setup command failed.";
    public const string SetupProgramReason = "A program the project's setup needs is not installed on this computer.";
    public const string SetupChangedFilesReason = "The setup changed files that could not be saved with the task, so the tests did not run.";
    public const string ToolsNeverInstalled = "Its tests could not run, because the project's tools were never installed.";
    public const string ProgramNotInstalled = "Its tests could not run, because a program they need is not installed on this computer.";
    public const string TestsDidNotPass = "Its tests did not pass.";

    /// <summary>"It tried 4 times and the AI rewrote the task once." (null after one try without a rewrite).</summary>
    public static string? TriedLine(int tries, bool rewritten) => (tries > 1, rewritten) switch
    {
        (true, true) => "It tried " + Count(tries) + " times and the AI rewrote the task once.",
        (true, false) => "It tried " + Count(tries) + " times.",
        (false, true) => "The AI rewrote the task once.",
        _ => null,
    };

    // The three sections under the panel's actions.
    public const string SaidLast = "What the AI said last";
    public const string AskedAndTook = "What it asked, and the answer the app took";

    /// <summary>"The app answered: stop and wait, the most careful option."</summary>
    public static string AppAnswered(string answer) => "The app answered: " + answer.TrimEnd('.') + ", the most careful option.";

    /// <summary>"Where it failed · the tests, on try 4" (no try named before the first one started).</summary>
    public static string WhereItFailed(string step, int tryNumber) =>
        ShellText.Join(["Where it failed", tryNumber > 0 ? step + ", on try " + Count(tryNumber) : step]);

    public const string TheTests = "the tests";
    public const string TheSetup = "the setup";
    public const string OpenTheLog = "Open the log";
    public const string CopyDetails = "Copy details";
    public const string LogHasAll = "The log has every command and its output.";
    public const string NoLogYet = "No log was written for this task yet.";
    public const string DetailsCopied = "Copied.";

    /// <summary>"The AI rewrote the task once, after try 2." (Show details).</summary>
    public static string RewroteAfter(int tryNumber) => "The AI rewrote the task once, after try " + Count(tryNumber) + ".";

    private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);
}
