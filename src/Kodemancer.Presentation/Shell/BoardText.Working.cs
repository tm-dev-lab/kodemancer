using System.Globalization;
using Kodemancer.Core.Delivery.Events;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22j: the words of who is working (gap5/BoardWhoIsWorking, BoardWhoIsWorkingFlyout, WhoIsWorkingNarrow, section 5 of the
/// notes): the live block on the card and its "Building now" flyout. Role words, display names, effort and tier words, times,
/// spend and plain step words only: never a command, a path, a prompt or model text.
/// </summary>
public static partial class BoardText
{
    public const string RoleBuilding = "Building";
    public const string RoleTesting = "Testing";
    public const string RoleReviewing = "Reviewing";

    /// <summary>Testing has no model: the app runs the proofs itself.</summary>
    public const string RunByKodemancer = "run by Kodemancer";

    public const string ShowWhoIsWorking = "Show who is working";
    public const string CloseWhoIsWorking = "Close who is working";

    public const string WhoLabel = "Who";
    public const string TheBuilder = "The builder";
    public const string TheBuilderDoes = "writes the code and its tests, then hands them to the reviewer";
    public const string TheReviewer = "The reviewer";
    public const string TheReviewerDoes = "reads the changes and the proof, then approves or turns the try down";
    public const string KodemancerItself = "Kodemancer itself";
    public const string KodemancerItselfDoes = "runs the task's proof on the work, with no AI";
    public const string ModelLabel = "Model";
    public const string TryLabel = "Try";
    public const string SpentSoFar = "Spent so far";
    public const string OnThisTask = "on this task";

    /// <summary>The model of the session has no price list, so its spend reads $0 (M3-27: never a silent $0).</summary>
    public const string NoPriceForModel = "this model has no price list, so its spend shows as $0";

    public const string UpdatesAsItWorks = "Updates as it works. Nothing here needs you.";

    /// <summary>A step with no plain words (owner, 2026-12-12: the card never looks stalled).</summary>
    public const string WorkingOnTheCode = "Working on the code";

    /// <summary>"Building now", "Reviewing now", "Testing now": the flyout's title.</summary>
    public static string RoleNow(string role) => role + " now";

    /// <summary>"high effort"; none for an unset effort ("default" is never shown).</summary>
    public static string? EffortWords(Core.Models.Effort? effort) => effort is null ? null : Settings.ModelsText.EffortName(effort) + " effort";

    /// <summary>"Standard kind of work" (the tier words of Settings).</summary>
    public static string KindOfWork(Core.Binding.Tier tier) => Settings.ModelsText.TierName(tier) + " kind of work";

    /// <summary>"started 10:41 · 3 min 12 s so far".</summary>
    public static string StartedSoFar(string time, TimeSpan elapsed) => "started " + time + " · " + Duration(elapsed) + " so far";

    /// <summary>"· for 6 s" after the current step.</summary>
    public static string ForHowLong(TimeSpan elapsed) => "for " + Duration(elapsed);

    /// <summary>"6 s", "3 min 12 s", "1 h 4 min": whole seconds, never negative.</summary>
    public static string Duration(TimeSpan span)
    {
        var s = Math.Max(0, (long)span.TotalSeconds);
        string N(long n) => n.ToString(CultureInfo.InvariantCulture);
        return s < 60 ? N(s) + " s" : s < 3600 ? N(s / 60) + " min " + N(s % 60) + " s" : N(s / 3600) + " h " + N(s % 3600 / 60) + " min";
    }

    /// <summary>
    /// The step in plain words, now ("Running the checkout test") or done ("Ran the checkout test"). <paramref name="proof"/> is
    /// the planner's name for the task's proof ("the checkout test"); without one the proof is "the proof".
    /// </summary>
    public static string Step(StepKind kind, string? proof, bool done) => (kind, done) switch
    {
        (StepKind.Read, false) => "Reading the code",
        (StepKind.Read, true) => "Read the code",
        (StepKind.Search, false) => "Searching the code",
        (StepKind.Search, true) => "Searched the code",
        (StepKind.ReadChanges, false) => "Reading the changes",
        (StepKind.ReadChanges, true) => "Read the changes",
        (StepKind.Change, false) => "Changing the code",
        (StepKind.Change, true) => "Changed the code",
        (StepKind.RunProof, false) => "Running " + (proof ?? "the proof"),
        (StepKind.RunProof, true) => "Ran " + (proof ?? "the proof"),
        (StepKind.RunCommand, false) => "Running a command",
        (StepKind.RunCommand, true) => "Ran a command",
        (StepKind.Submit, false) => "Handing the work to the reviewer",
        (StepKind.Submit, true) => "Handed the work to the reviewer",
        (StepKind.AskSetup, false) => "Asking for a setup step on this computer",
        (StepKind.AskSetup, true) => "Asked for a setup step on this computer",
        (_, false) => WorkingOnTheCode,
        _ => "Worked on the code",
    };

    /// <summary>The session's first step: what it started from (the builder: the task and its proof; the reviewer: the changes).</summary>
    public static string StartedFrom(SessionRole role, bool done) => (role, done) switch
    {
        (SessionRole.Reviewer, false) => "Starting from the changes and the proof",
        (SessionRole.Reviewer, true) => "Started from the changes and the proof",
        (_, false) => "Starting from the task and its proof",
        _ => "Started from the task and its proof",
    };

    /// <summary>
    /// What Narrator reads for the live block, always whole: "Building with Haiku 5.5, high effort. Running the orders check.
    /// Show who is working". Testing: "Testing, run by Kodemancer. Running the cart test. Show who is working".
    /// </summary>
    public static string WorkingName(string role, string? model, string? effort, string? step)
    {
        var who = model is null ? role : role + " with " + model + (effort is null ? string.Empty : ", " + effort);
        return who + ". " + (step is null ? string.Empty : step + ". ") + ShowWhoIsWorking;
    }
}
