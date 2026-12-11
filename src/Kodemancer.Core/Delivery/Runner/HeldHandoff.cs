using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-13 (orchestrator, 2026-12-11; follows the owner-approved gap2/StatesB; BLUEPRINT §4.1 "nothing unproven is integrated"):
/// a COMPLETED feature whose final check failed (DLV-095: a proof failed on the integrated work, goals still not met after the one
/// fix task, or the fix declined) or could not run is not handed off. The base branch is never moved and no file is touched:
/// this only reads Git to say where the work is and to give the same safe command as <see cref="BaseHandoff"/>'s fallback
/// (plain validated names only, G-01; the folder to run it in apart). Guided and Autonomous alike: autonomy never lands
/// unproven work. A base already at the tip (brought in by hand, or delivered before this rule) is reported as delivered.
/// </summary>
public static class HeldHandoff
{
    /// <summary>The held code for a saved final verdict, or null when the verdict lets the hand-off go ahead (passed, or none).</summary>
    public static string? CodeFor(FinalVerificationState? final) => final?.Status switch
    {
        FinalVerificationStatus.Failed => HandoffCodes.HeldNotProven,
        FinalVerificationStatus.Unavailable => HandoffCodes.HeldNotChecked,
        _ => null,
    };

    /// <summary>
    /// M3-33: the held code for the feature as saved. A feature with a planned fix (<see cref="SpecState.Fixes"/>) is handed off
    /// only after a final check that passed since: a failed one holds it as not proven, anything else (the fix not checked yet, a
    /// run without the final check) as not checked. Without a planned fix this is <see cref="CodeFor(FinalVerificationState?)"/>.
    /// </summary>
    public static string? CodeForFeature(SpecState spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Fixes.Count == 0)
            return CodeFor(spec.Final);
        return spec.Final?.Status switch
        {
            FinalVerificationStatus.Passed => null,
            FinalVerificationStatus.Failed => HandoffCodes.HeldNotProven,
            _ => HandoffCodes.HeldNotChecked,
        };
    }

    public static HandoffState Run(GitRepository main, string specId, string? baseBranch, string? baseSha, string code, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(main);
        var integration = WorktreeLayout.IntegrationBranch(specId);
        var root = Path.TrimEndingDirectorySeparator(main.WorkingDirectory ?? main.GitDir);
        var tip = GitRefs.Tip(main, "refs/heads/" + integration).TryGetValue(out var t) ? t : null;
        var badName = baseBranch is not null && GitNames.CheckRef("refs/heads/" + baseBranch) is not null;
        var target = baseBranch is null || badName ? "your branch" : baseBranch;
        var why = code == HandoffCodes.HeldNotChecked
            ? $"the final check could not run, so {target} was not changed; the work is kept on {integration} until the final check runs again"
            : $"the final check did not prove the feature, so {target} was not changed; the work is kept on {integration}";
        HandoffState Out(string detail, string? command = null, string? runIn = null, string? outCode = null) =>
            new(outCode ?? code, detail, command, now) { Tip = tip, RunIn = command is null ? null : runIn ?? root };
        if (tip is null)
            return Out(why);
        if (badName) // review round 2: a recorded name Git refuses is not "not recorded"
            return Out(why + $"; the base branch name recorded at approval is not a valid branch name: merge {integration} into the branch you want yourself");
        if (baseBranch is null || baseSha is null || GitNames.CheckSha(baseSha, "base") is not null)
            return Out(why + $"; the base branch was not recorded at approval: merge {integration} into the branch you want yourself");
        if (!GitRefs.Tip(main, "refs/heads/" + baseBranch).TryGetValue(out var current) || current is null)
            return Out(why + $"; {baseBranch} cannot be read: switch to it and merge {integration} yourself");
        if (current == tip)
            return Out($"{baseBranch} is at {tip[..8]} ({integration})", outCode: HandoffCodes.Delivered); // brought in already
        var place = GitBranches.CheckedOutAt(main, "refs/heads/" + baseBranch);
        var runIn = place.TryGetValue(out var used) && used?.WorktreePath is { } folder ? folder : root;
        var facts = BaseHandoff.Facts(main, baseSha, current, tip);
        var ff = facts.TryGetValue(out var f) && f.Unmoved && f.FastForward;
        var command = BaseHandoff.Command(baseBranch, integration, ff);
        return command is null ? Out(why + BaseHandoff.NoCommand(baseBranch, integration, ff)) : Out(why, command, runIn);
    }
}
