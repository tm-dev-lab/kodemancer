using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-36 (owner, 2026-12-11: the app resolves it itself): the person's branch moved on while the feature was built, so the
/// hand-off could not fast-forward it (<see cref="HandoffCodes.BaseMoved"/>, <see cref="HandoffCodes.NotFastForward"/>). Before
/// the final check, the branch's new commits are brought into the feature's branch locally (<see cref="GitMerge"/>, a merge
/// commit; the person's branch is never touched, nothing is pushed, rewritten or forced), so the check runs on the work as it
/// will land and the hand-off can then fast-forward. Only when the final check runs (it is on and the plan has global criteria),
/// and its verdict is none yet, passed or "could not run": a feature that failed or waits on a fix is never moved (M3-33). Left as
/// today when the branch was rewritten (the approval point is no longer in it), when the merge conflicts, and always when the
/// person's side changed a file the feature changed too (never resolved automatically, in any mode: M3-39's question).
/// Crash-safe: the verdict is re-armed (could not run: held, never handed off unchecked) before the ref moves, by a compare
/// from the tip read; a rerun finds the base already in and checks again.
/// </summary>
internal static class BaseCatchUp
{
    public static DeliveryWarning? Run(RunnerParts parts, RunState state)
    {
        var s = state.State;
        if (s.BaseBranch is not { } baseBranch || s.BaseSha is not { } baseSha || GitNames.CheckRef("refs/heads/" + baseBranch) is not null
            || GitNames.CheckSha(baseSha, "base") is not null)
            return null;
        if (s.Final?.Status is not (null or FinalVerificationStatus.Passed or FinalVerificationStatus.Unavailable))
            return null;
        var integrationRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(s.SpecId);
        if (!GitRefs.Tip(parts.Main, integrationRef).TryGetValue(out var tip) || tip is null
            || !GitRefs.Tip(parts.Main, "refs/heads/" + baseBranch).TryGetValue(out var current) || current is null || current == tip)
            return null;
        if (s.Handoff is { IsDelivered: true } || GitBranches.IsAncestor(parts.Main, tip, current) is not { IsSuccess: true, Value: false })
            return null; // already delivered, or the project already holds the feature (merged by hand, then more work): nothing to bring in
        if (GitBranches.IsAncestor(parts.Main, current, tip) is not { IsSuccess: true, Value: false })
            return null; // already in (a fast-forward), or unreadable: the hand-off decides as before
        if (current != baseSha && GitBranches.IsAncestor(parts.Main, baseSha, current) is not { IsSuccess: true, Value: true })
            return null; // rewritten since approval: never guessed at
        if (GitMerge.ChangedOnBothSides(parts.Main, tip, current) is not { IsSuccess: true, Value: not null })
            return null; // no shared history, or unreadable: the hand-off decides as before
        // M3-39: a file both sides changed differently is never merged alone, in any mode: the hand-off asks which version goes in.
        if (!SameFileFacts.Committed(parts.Main, baseSha, current, tip).TryGetValue(out var both))
            return null;
        if (both.Count > 0)
            return new DeliveryWarning(RunnerCodes.BaseSameFile,
                $"{baseBranch} moved since approval and changed {both.Count} file(s) the feature changed too ({string.Join(", ", both.Take(3).Select(f => f.Path))}{(both.Count > 3 ? ", ..." : "")}); left for you");
        var merged = GitMerge.Merge(parts.Main, tip, current, $"kodemancer: bring {baseBranch} into {s.SpecId}\n", parts.Identity, parts.Options.Clock());
        if (!merged.TryGetValue(out var commit))
            return new DeliveryWarning(merged.Error.Code, $"{baseBranch} could not be brought into the feature: {merged.Error.Detail}");
        // Re-armed before the ref moves: a kill in between checks again, and never hands off on the earlier verdict.
        if (s.Final is { } final && state.ResetFinal(final with { Status = FinalVerificationStatus.Unavailable, Detail = $"{baseBranch} was brought in; checking again" }) is { } notSaved)
            return new DeliveryWarning(notSaved.Code, notSaved.Detail);
        parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.BeforeBaseBroughtIn);
        var moved = GitRefs.AdvanceFromExpected(parts.Main, integrationRef, tip, commit, $"kodemancer: bring {baseBranch} into {s.SpecId}", parts.Identity);
        if (!moved.IsSuccess)
            return new DeliveryWarning(moved.Error.Code, moved.Error.Detail);
        parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.AfterBaseBroughtIn);
        return new DeliveryWarning(RunnerCodes.BaseBroughtIn, $"{baseBranch} moved since approval ({baseSha[..8]} -> {current[..8]}); brought into the feature and checked again");
    }
}
