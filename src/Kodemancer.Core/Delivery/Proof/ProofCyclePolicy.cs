using System.Globalization;

namespace Kodemancer.Core.Delivery.Proof;

public enum ProofNextStep
{
    /// <summary>The proof passed (flaky included): go to review.</summary>
    Review,

    /// <summary>Send the failure back to the executor for another test cycle.</summary>
    RetryExecutor,

    /// <summary>Stop: the task is BLOCKED with <see cref="ProofCycleDecision.Block"/>.</summary>
    Blocked,
}

public sealed record ProofCycleDecision(ProofNextStep Step, BlockInfo? Block = null);

/// <summary>
/// The test-cycle decision after one proof run, pure. The loop and the persisted counters belong to the delivery
/// runner (M2-11); this only says what comes next.
/// </summary>
public static class ProofCyclePolicy
{
    /// <summary>ch03 q6 (Aider <c>max_reflections = 3</c>) over DLV-033's Nants default of 5.</summary>
    public const int DefaultMaxCycles = 3;

    /// <param name="evidence">The run just finished.</param>
    /// <param name="cycle">1-based number of this test cycle within the attempt.</param>
    /// <param name="previous">The signature of the previous failed cycle of the same attempt, if any.</param>
    /// <param name="maxCycles">Test cycles allowed per attempt.</param>
    public static ProofCycleDecision Decide(ProofEvidence evidence, int cycle, FailureSignature? previous, int maxCycles = DefaultMaxCycles)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cycle);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCycles);
        switch (evidence.Status)
        {
            case ProofStatus.Passed or ProofStatus.PassedFlaky:
                return new(ProofNextStep.Review);
            case ProofStatus.MissingProgram or ProofStatus.Refused:
                // DLV-039: a missing program is Environmental, not a code defect; a refused entry is a plan error the
                // executor cannot fix (task files are the planner's). Neither spends cycles.
                return new(ProofNextStep.Blocked, evidence.Problem
                    ?? new BlockInfo(ProofCodes.InvalidEntry, BlockClass.Quality, "the proof could not run"));
        }
        if (evidence.Failure is { } failure && failure.SameAs(previous))
        {
            // DLV-035: the same failure twice in a row is no progress; do not spend the remaining cycles.
            return Blocked($"no progress: the same failure twice in a row (entry {failure.EntryIndex + 1})");
        }
        if (cycle >= maxCycles)
        {
            // DLV-033: the cycle budget of the attempt is spent.
            return Blocked(string.Create(CultureInfo.InvariantCulture, $"tests failed {cycle} times"));
        }
        return new(ProofNextStep.RetryExecutor);
    }

    private static ProofCycleDecision Blocked(string detail) =>
        new(ProofNextStep.Blocked, new BlockInfo(ProofCodes.TestsFailed, BlockClass.Quality, detail));
}
