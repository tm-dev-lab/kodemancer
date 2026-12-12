using System.Text;
using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;

namespace Kodemancer.Core.Tests.Delivery.Executor;

public sealed partial class ExecutorBriefTests
{
    private static readonly string[] Headings = ["## Objective", "## Acceptance criteria", "## Scope", "## Proof"];

    internal static TaskDocument Task(IReadOnlyList<string>? scope = null) =>
        new("T1", "Add the parser", [], scope ?? ["src/**"], TaskTier.Normal, ["style"], ["tool-a check", "tool-b verify"], [],
            "Parse the input.", ["Reads the fields.", "Rejects bad input."], []);

    internal static Finding OpenFinding(string id = "F-01") =>
        new(id, FindingSeverity.High, "src/a.txt:3", "Crashes on empty input.", "A coded error.", "Check for empty.", FindingStatus.Open);

    [Fact]
    public void Build_Task_HasObjectiveCriteriaScopeAndProofInOrder_RPL003()
    {
        var brief = ExecutorBrief.Build(new BriefInput(Task(), [], []));

        Assert.Contains("# Task T1: Add the parser", brief, StringComparison.Ordinal);
        Assert.Contains("1. Reads the fields.\n2. Rejects bad input.\n", brief, StringComparison.Ordinal);
        Assert.Contains("- `src/**`", brief, StringComparison.Ordinal);
        Assert.Contains("- `tool-a check`\n- `tool-b verify`", brief, StringComparison.Ordinal);
        var order = Headings.Select(h => brief.IndexOf(h, StringComparison.Ordinal)).ToList();
        Assert.All(order, i => Assert.True(i >= 0));
        Assert.Equal(order.Order(), order);
        Assert.DoesNotContain("## Open findings", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("## Progress", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("## Last proof failure", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_LongSkill_IsCutAt2KiBPerSkill()
    {
        var brief = ExecutorBrief.Build(new BriefInput(Task(), [new("style", new string('a', 5000)), new("tests", "short guidance")], []));

        var skill = SkillBody().Match(brief).Groups[1].Value;
        Assert.Equal(ExecutorBrief.SkillBytes, Encoding.UTF8.GetByteCount(skill));
        Assert.Contains("[cut]\n\n## Skill: tests (guidance)\nshort guidance\n", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_FindingsFailureAndProgress_AreIncluded_RPL022()
    {
        var failure = "head-line\n" + new string('x', 20_000) + "\nlast line: assertion failed é";
        var brief = ExecutorBrief.Build(new BriefInput(Task(), [], [OpenFinding()], failure, "Did step 1 and 2."));

        Assert.Contains("F-01 [HIGH] src/a.txt:3: Crashes on empty input. Expected: A coded error. Recommendation: Check for empty.", brief, StringComparison.Ordinal);
        Assert.Contains("last line: assertion failed é\n", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("head-line", brief, StringComparison.Ordinal);
        Assert.Contains("[cut]\n", brief, StringComparison.Ordinal);
        Assert.Contains("## Progress of the previous session (continue from here; do not redo work already on the branch)\nDid step 1 and 2.", brief, StringComparison.Ordinal);
        Assert.True(brief.IndexOf("## Progress", StringComparison.Ordinal) > brief.IndexOf("## Open findings", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_StoredTexts_AreRedactedBeforeTheModelSeesThem_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        var finding = OpenFinding() with { Description = "Leaks " + key };
        var input = new BriefInput(Task(), [new("style", "use " + key)], [finding], "failed with " + key, "progress " + key);

        var brief = ExecutorBrief.Build(input);

        Assert.DoesNotContain(key, brief, StringComparison.Ordinal);
        Assert.Equal(4, Regex.Count(brief, Regex.Escape(Kodemancer.Core.Permissions.SecretRedactor.Mask)));
    }

    [Fact]
    public void Build_RedactorTimesOut_WithholdsTheText_DLV048()
    {
        var input = new BriefInput(Task(), [], [OpenFinding()], "tail", "progress");

        var brief = ExecutorBrief.Build(input, _ => throw new RegexMatchTimeoutException());

        Assert.Contains(Kodemancer.Core.Delivery.Proof.ProofRunner.Unredactable, brief, StringComparison.Ordinal);
        Assert.DoesNotContain("Crashes on empty input", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("progress\n", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_EmptyScope_SaysToAskForScope()
    {
        var brief = ExecutorBrief.Build(new BriefInput(Task(scope: []), [], []));

        Assert.Contains("(none: ask with needs_scope before writing)", brief, StringComparison.Ordinal);
    }

    /// <summary>M3-22l (owner's second run): in Autonomous a write outside the scope goes ahead and the reviewer judges it; the brief says so.</summary>
    [Fact]
    public void Build_Autonomous_SaysOutsideWritesGoAheadAndNeverToAskForScope()
    {
        var brief = ExecutorBrief.Build(new BriefInput(Task(), [], []) { Autonomous = true });

        Assert.Contains("## Scope (where this task's changes belong)\n- `src/**`\n" + ExecutorBrief.OutsideScopeAutonomous, brief, StringComparison.Ordinal);
        Assert.Contains("a file outside the scope that the task needs may be written", brief, StringComparison.Ordinal);
        Assert.Contains("the reviewer judges every file outside the scope", brief, StringComparison.Ordinal);
        Assert.Contains("Never ask for scope or write access", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("you may write only here", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("ask with needs_scope", ExecutorBrief.Build(new BriefInput(Task(scope: []), [], []) { Autonomous = true }), StringComparison.Ordinal);
    }

    /// <summary>M3-22l: Guided keeps today's wording: write only in the scope, ask with needs_scope for more.</summary>
    [Fact]
    public void Build_Guided_KeepsWriteOnlyHereAndAskForScope()
    {
        var brief = ExecutorBrief.Build(new BriefInput(Task(), [], []));

        Assert.Contains("## Scope (you may write only here)\n- `src/**`\n\n## Proof", brief, StringComparison.Ordinal);
        Assert.DoesNotContain(ExecutorBrief.OutsideScopeAutonomous, brief, StringComparison.Ordinal);
        Assert.DoesNotContain("Never ask for scope", brief, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"## Skill: style \(guidance\)\n(a+)\n\[cut\]")]
    private static partial Regex SkillBody();
}
