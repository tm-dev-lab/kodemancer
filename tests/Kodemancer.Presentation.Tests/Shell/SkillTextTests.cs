using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22k: each piece of extra know-how in the plan pane says whose it is and what the plan does with it.</summary>
public sealed class SkillTextTests
{
    [Theory]
    [InlineData(SkillRole.Builder, SkillChange.New, false, "api (for the builder, new)")]
    [InlineData(SkillRole.Reviewer, SkillChange.Reused, false, "api (for the reviewer)")]
    [InlineData(SkillRole.Builder, SkillChange.Changed, true, "api (for the builder, improved, changed outside a plan)")]
    [InlineData(SkillRole.Builder, SkillChange.Missing, false, "api (for the builder, not found)")]
    public void Skill_RoleAndChange_PlainWords(SkillRole role, SkillChange change, bool edited, string expected) =>
        Assert.Equal(expected, ConversationText.Skill("api", role, change, edited));
}
