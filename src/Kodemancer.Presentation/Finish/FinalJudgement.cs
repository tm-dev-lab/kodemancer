using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-13 review F-01: whether the reviewer judged the goals at all. The final verification runs every test first and asks the
/// reviewer only when they all pass (DLV-095), so after a failed test no goal was judged: its criteria list is empty and its
/// "unmet" line names the test, not a goal. Such a check, and one that could not run, shows its goals as not checked, never met.
/// </summary>
public static class FinalJudgement
{
    public static bool ProofFailed(FinalVerificationState? final) => final is not null && final.Proofs.Any(p => p.ExitCode != 0 || p.TimedOut);

    /// <summary>A saved verdict whose goals were never judged (a test failed first, or the check could not run).</summary>
    public static bool Unjudged(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Final is not { } final)
            return false;
        if (final.Status == FinalVerificationStatus.Unavailable)
            return true;
        if (final.Criteria.Count > 0 || final.Status == FinalVerificationStatus.Passed)
            return false;
        // Files from before M3-13 keep no criteria: a goal named in the unmet or unverified lines was judged.
        return !final.Unmet.Concat(final.Pending).Any(u => facts.Goals.Any(g => u.StartsWith(g.Ref + ":", StringComparison.Ordinal)));
    }

    /// <summary>The user's branch, as the feature recorded it at approval ("main" only when none was recorded).</summary>
    public static string Branch(FinishFacts facts) => facts?.BaseBranch ?? "main";

    /// <summary>The feature is on the user's branch (delivered, or delivered before held work was kept back).</summary>
    public static bool OnBranch(FinishFacts facts) => facts?.Handoff?.IsDelivered == true;
}
