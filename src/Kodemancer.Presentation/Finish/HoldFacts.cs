using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Presentation.Finish;

/// <summary>A goal the final check did not find met, verbatim as the plan wrote it, and what the reviewer saw (its own words).</summary>
public sealed record HoldGoal(string Goal, string? Saw);

/// <summary>
/// M3-33 (gap3/HeldPlanFix): why a finished feature is on hold, in the facts every held panel shares (Delivery, Final check,
/// Needs you, the fix conversation's context card), so the goal and the reviewer's words read the same everywhere.
/// </summary>
/// <param name="NotChecked">The final check could not run (<c>held_not_checked</c>): nothing to fix, Check again.</param>
/// <param name="Unmet">The goals judged not met (or not proven), in the plan's order.</param>
/// <param name="TestFailed">A test failed on the finished work, so no goal was judged (DLV-095).</param>
/// <param name="AutoFixFailed">Kodemancer's own fix task ran and the check still failed.</param>
/// <param name="Rounds">Fixes the person approved for this feature (each ran and the check still failed while it is held).</param>
/// <param name="Tasks">The feature's tasks, all finished.</param>
public sealed record HoldFacts(bool NotChecked, IReadOnlyList<HoldGoal> Unmet, bool TestFailed, bool AutoFixFailed, int Rounds, int Tasks)
{
    /// <summary>The automatic fix was confirmed by the mode, so Kodemancer really tried it on its own (not a person's confirmation).</summary>
    public bool FixOnItsOwn { get; init; }

    /// <summary>How many goals the panels count: at least one, unless a test failed or the check did not run.</summary>
    public int Count => Math.Max(1, Unmet.Count);

    /// <summary>Plan the fix is offered: something was found missing (a goal or a test), never when the check could not run.</summary>
    public bool CanPlanFix => !NotChecked;

    /// <summary>The held facts of a feature whose hand-off is <paramref name="code"/>; null when it is not held.</summary>
    public static HoldFacts? Of(string? code, FinalVerificationState? final, IReadOnlyList<GlobalCriterion> goals, int tasks, int rounds)
    {
        ArgumentNullException.ThrowIfNull(goals);
        if (code is not (HandoffCodes.HeldNotProven or HandoffCodes.HeldNotChecked))
            return null;
        var notChecked = code == HandoffCodes.HeldNotChecked;
        var unmet = notChecked || final is null ? [] : UnmetGoals(final, goals);
        return new HoldFacts(notChecked, unmet, !notChecked && unmet.Count == 0 && FinalJudgement.ProofFailed(final), final is { Fix: not null, ConfirmedBy: not null },
            rounds, tasks) { FixOnItsOwn = final is { Fix: not null, ConfirmedBy: FinalFixConfirmedBy.Mode } };
    }

    private static List<HoldGoal> UnmetGoals(FinalVerificationState final, IReadOnlyList<GlobalCriterion> goals)
    {
        string GoalText(string reference, string fallback) => goals.FirstOrDefault(g => g.Ref == reference)?.Text ?? fallback;
        if (final.Criteria.Count > 0)
            return final.Criteria.Where(c => c.Status is FinalCriterionStatus.NotMet or FinalCriterionStatus.Unverified)
                .Select(c => new HoldGoal(GoalText(c.Ref, c.Text), c.Status == FinalCriterionStatus.NotMet ? c.Evidence : FinishText.NotProvenBody)).ToList();
        // Files from before M3-13 keep only the "G1: text" lines.
        return goals.Where(g => final.Unmet.Concat(final.Pending).Any(u => u.StartsWith(g.Ref + ":", StringComparison.Ordinal)))
            .Select(g => new HoldGoal(g.Text, null)).ToList();
    }
}
