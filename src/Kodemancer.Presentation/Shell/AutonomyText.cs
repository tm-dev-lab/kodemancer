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

    public const string WillDecide = "What Kodemancer will decide on its own";

    public const string CommandsTitle = "Run the commands it needs";
    public const string CommandsBody = "Inside this project, within the app's limits. Anything that cannot be undone outside the project is refused, and it finds another way.";
    public const string ScopeTitle = "Change files beyond a task's plan";
    public const string ScopeBody = "Only when the reviewer approves the change.";
    public const string RewriteTitle = "Rewrite a stuck task once";
    public const string RewriteBody = "Then give it one more try.";
    public const string QuestionsTitle = "Answer its own questions";
    public const string QuestionsBody = "Always with the most careful option.";
    public const string ChecksTitle = "Refuse work that weakens your tests";
    public const string ChecksBody = "It redoes the work. Weakened tests never reach main.";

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
    public const string IdentityBody = "Your answer is saved with your name from Git, and Git has no name or email set on this computer. Kodemancer never sets them for you.";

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
        feature + " will keep going without waiting for you. Every change is still tested and reviewed before it reaches main, and each decision made alone is written down.";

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
}
