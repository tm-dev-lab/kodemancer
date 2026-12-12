using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Skills;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-22k: what each session of the task gets from its skills, and the DLV-005 check that covers the skill files as it covers
/// the task file: a skill whose bytes are not the approved ones (edited, removed, or never approved) waits for approval.
/// </summary>
internal sealed partial class TaskRun
{
    /// <summary>Why the task is not the approved one (its file, or a skill it uses); null when it is.</summary>
    private string? ApprovalDrift()
    {
        if (!string.Equals(Task.ApprovalHash, input.FileHash, StringComparison.OrdinalIgnoreCase))
            return Task.ApprovalHash is null ? "the task file has no approval hash; approve the plan" : "the task file changed after approval; approve it again";
        return SkillPlan.Drift(state.State.SkillHashes, input.Task.Skills, input.Skills);
    }

    /// <summary>The builder's skills (RPL-055: guidance after the role rules).</summary>
    private IReadOnlyList<TaskSkill> BuilderSkills => [.. input.Skills.Where(s => s.Role == SkillRole.Builder)];

    /// <summary>The reviewer's skills: what to check in this project and how to judge it; never a criterion (RPL-055).</summary>
    private IReadOnlyList<TaskSkill> ReviewerSkills => [.. input.Skills.Where(s => s.Role == SkillRole.Reviewer)];
}
