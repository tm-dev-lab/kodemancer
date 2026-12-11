namespace Kodemancer.Core.Permissions;

/// <summary>
/// LTP-039 base tool lists per role. Enforced twice by <see cref="Tools.ToolRegistry.ForRole"/>:
/// in the definitions offered to the model and at execution (<c>not permitted</c>). Names follow
/// the tools as built (<c>search</c> is the rulebook's <c>search_code</c>; <c>str_replace</c> is an edit tool). Conditional
/// tools (internet, screenshots, knowledge base...) arrive with the features that offer them.
/// </summary>
public static class RoleToolMatrix
{
    private static readonly IReadOnlySet<string> Architect = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "list_dir", "search", "run_command",
        "write_plan", "ask_questions", // M2-16 (RPL-002, RPL-033): the planner's plan write and its one round of questions.
        "write_profile", // M3-23: the project analysis' one write, .kodemancer/project.md only.
        "write_fix", // M3-33: the fix planner's proposal for a held feature; nothing is written until the person approves it.
    };

    private static readonly IReadOnlySet<string> Developer = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "list_dir", "search", "write_file", "apply_patch", "str_replace", "run_command", "run_browser_tests",
        "request_host_setup", // Decision Log Q2, LTP-058 Kodemancer override.
        "submit_result", // M2-07 (RPL-004); Q9: no live ask_architect, needs_scope and question are typed results.
    };

    private static readonly IReadOnlySet<string> Reviewer = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "list_dir", "search", "diff_file",
    };

    public static IReadOnlySet<string> ToolsFor(AgentRole role) => role switch
    {
        AgentRole.Architect => Architect,
        AgentRole.Developer => Developer,
        _ => Reviewer,
    };
}
