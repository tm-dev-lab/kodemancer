using System.Globalization;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22h: the words of the Board's final-check panel, its running line and the delivered card (gap5/BoardFinalCheck,
/// BoardFinalCheckLight, BoardFinalCheckMet, as approved on 2026-12-12).
/// </summary>
public static partial class BoardText
{
    public const string AllDeliveredCheckRunning = "All tasks delivered · Final check running";
    public const string FinalCheckLede = "Kodemancer checks the whole feature once more on a clean copy, before it goes into your project. Nothing needs you; you can keep working.";
    public const string WhatItIsDoing = "What it is doing";

    /// <summary>The panel's name for Narrator (a section).</summary>
    public const string FinalCheckSection = "Final check";

    public const string PreparingCopy = "Preparing a clean copy";
    public const string MakingCopy = "Making a copy of the finished work, apart from your folder";
    public const string CopyReadyLine = "Ready · the finished work, apart from your folder";
    public const string Ready = "Ready";
    public const string RunningFullProofs = "Running the full proofs";
    public const string CheckingEachGoal = "Checking each goal";
    public const string CheckedAfterProofs = "Checked after the proofs";
    public const string SecondAiChecked = "A second AI checked it on the finished work.";
    public const string ThenAdded = "Then it is added to your project and the final report opens.";
    public const string ReportOpensSoon = "The final report opens in a moment.";
    public const string NothingNeedsYou = "Nothing needs you";

    /// <summary>The tails of the running line's "Final check running: …", one per step.</summary>
    public const string StepCopy = "a clean copy";
    public const string StepProofs = "the full proofs";
    public const string StepGoals = "each goal";

    public const string FinalCheckRunning = "Final check running";
    public const string GoalsMetAdding = "Every goal is met · Adding it to your project";
    public const string GoalsMetLede = "The final check passed. Kodemancer is putting the finished work into your project now.";
    public const string GoalsMetLine = "Every goal is met · adding it to your project";

    /// <summary>The panel's title once the feature is in the person's project (DeliveredTransition, before the report opens).</summary>
    public const string FeatureDelivered = "Feature delivered";

    public const string GapTitle = "Final check found a gap · Kodemancer is fixing it by itself";
    public const string GapFooter = "Then every goal is checked again.";
    public const string TryingOnceMore = "Trying once more";

    /// <summary>The Board header's tail while the check runs, and once it passed ("Robot dog shop · final check running").</summary>
    public const string HeaderFinalCheck = "final check running";
    public const string HeaderAdding = "adding to your project";

    // Step states, for Narrator ("Running the full proofs, in progress").
    public const string StepDone = "done";
    public const string StepInProgress = "in progress";
    public const string StepWaiting = "waiting";
    public const string StepFailed = "failed";

    /// <summary>"Final check running: the full proofs"; "Final check running" when the step is not known (no events seen).</summary>
    public static string FinalRunning(string? step) => step is null ? FinalCheckRunning : FinalCheckRunning + ": " + step;

    /// <summary>"4 of 6 · the tests of every task, together".</summary>
    public static string ProofsProgress(int passed, int total) => $"{N(passed)} of {N(total)} · the tests of every task, together";

    /// <summary>"6 of 6 passed".</summary>
    public static string ProofsPassed(int passed, int total) => $"{N(passed)} of {N(total)} passed";

    /// <summary>"After the proofs · a second AI checks the 3 goals" ("the goal" for one).</summary>
    public static string GoalsWaiting(int goals) => goals == 1
        ? "After the proofs · a second AI checks the goal"
        : $"After the proofs · a second AI checks the {N(goals)} goals";

    /// <summary>"3 of 3 met".</summary>
    public static string GoalsMet(int met, int total) => $"{N(met)} of {N(total)} met";

    /// <summary>"Running for 2:14": the time since the check started, never an estimate.</summary>
    public static string RunningFor(TimeSpan elapsed) => "Running for " + Clock(elapsed);

    /// <summary>"Took 3:41".</summary>
    public static string Took(TimeSpan elapsed) => "Took " + Clock(elapsed);

    /// <summary>"m:ss", minutes not capped ("62:05"); a negative time (a clock that moved back) reads 0:00.</summary>
    public static string Clock(TimeSpan elapsed)
    {
        var seconds = (long)Math.Max(0, Math.Floor(elapsed.TotalSeconds));
        return N(seconds / 60) + ":" + (seconds % 60).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>"Feature on hold · one goal is still not met" (the lane's panel when the check held the feature).</summary>
    public static string HeldTitle(string reason) => "Feature on hold · " + reason;

    /// <summary>"Preparing a clean copy, done": a step's (or a proof's) name with its state, for Narrator.</summary>
    public static string WithState(string name, string state) => name + ", " + state;

    /// <summary>"The cart test" in the panel, from the card's proof name ("the cart test") or its first proof line.</summary>
    public static string ProofRowName(string? name, string? firstLine, string title) => (name ?? firstLine) is { Length: > 0 } shown
        ? char.ToUpperInvariant(shown[0]) + shown[1..]
        : title;

    /// <summary>The number pill's name for Narrator: "Task 1, delivered" (gap5/BoardFinalCheck), else "Task 3".</summary>
    public static string TaskNumberName(string number, bool delivered) => delivered ? $"Task {number}, delivered" : $"Task {number}";

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);
}
