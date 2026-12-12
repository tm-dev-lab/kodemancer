using Kodemancer.Core.Delivery.TryIt;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-22i (owner: "the plan proposes, the final check confirms"): the approved "How to try it" checked on the final check's clean
/// copy of the integration tip, in the same pass as the goals, with no AI call (<see cref="TryItCheck"/>). What it drops or
/// replaces is said as a run warning; the result is saved with the verdict (<see cref="FinalVerificationState.TryIt"/>).
/// </summary>
internal sealed partial class FinalVerification
{
    /// <summary>The confirmed try-it of this try of the check; null without one in the plan or with nothing left.</summary>
    private TryItPlan? _tryIt;

    /// <param name="ran">The setup and proof commands that ran and passed on this copy.</param>
    private void ConfirmTryIt(string worktree, IReadOnlyCollection<string> ran)
    {
        if (spec.TryIt is not { } plan)
            return;
        var checkedOne = TryItCheck.Confirm(plan, worktree, ran);
        _tryIt = checkedOne.Confirmed is { } kept ? TryItCheck.Redacted(kept, Redact) : null;
        foreach (var replaced in checkedOne.Replaced)
            _warnings.Add(new DeliveryWarning(RunnerCodes.TryItCorrected, Redact("how to try it: " + replaced)));
        foreach (var dropped in checkedOne.Dropped)
            _warnings.Add(new DeliveryWarning(RunnerCodes.TryItCorrected, Redact("how to try it, left out: " + dropped)));
    }
}
