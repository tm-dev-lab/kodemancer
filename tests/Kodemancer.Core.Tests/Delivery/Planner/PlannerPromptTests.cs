using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;

namespace Kodemancer.Core.Tests.Delivery.Planner;

public sealed partial class PlannerPromptTests
{
    [Fact]
    public void Full_AtMost60Lines_RPL060()
    {
        var lines = PlannerPrompt.Full.Split('\n').Length;
        Assert.True(lines <= PlannerPrompt.MaxLines, $"{lines} lines");
    }

    [Fact]
    public void Text_NoCapsEmphasisNoStackToolOrTestCommandNames_RPL060_Principle8And9()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "README", "DRAFT" };
        var caps = CapsWord().Matches(PlannerPrompt.Full).Select(m => m.Value).Where(w => !allowed.Contains(w)).ToList();
        Assert.Empty(caps);
        foreach (var banned in new[] { "npm", "dotnet", "pytest", "cargo", "python", "java", "node", "gradle", "maven", "makefile", "run_command", "test.sh" })
        {
            Assert.DoesNotContain(banned, PlannerPrompt.Full, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Text_ReadmeRuleIsOneLine_AndTheSnapshotLineIsThere_Q18_RPL036()
    {
        Assert.Single(PlannerPrompt.Text.Split('\n'), l => l.Contains("README", StringComparison.Ordinal));
        Assert.Contains("State claims come from the snapshot; verify with tools if missing.", PlannerPrompt.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_QuestionRule_FollowsContextAndGoalAndNamesNoTopic_RPL033_Principle8()
    {
        var rule = string.Join('\n', PlannerPrompt.Text.Split('\n').Where(l =>
            l.Contains("ask_questions", StringComparison.Ordinal) || l.Contains("leaves open", StringComparison.Ordinal)));
        foreach (var phrase in new[] { "repository's state", "request's goal", "costly to reverse", "already settles", "only those", "write their own answer", "Assumptions" })
        {
            Assert.Contains(phrase, rule, StringComparison.Ordinal);
        }
        foreach (var topic in new[] { "language", "framework", "database", "storage", "stack", "runtime", "library", "platform", "always ask" })
        {
            Assert.DoesNotContain(topic, rule, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void AskQuestionsTool_Description_MatchesTheRule_KeepsTheLimits_RPL033()
    {
        var tool = new AskQuestionsTool();
        Assert.Contains("costly to reverse", tool.Definition.Description, StringComparison.Ordinal);
        Assert.Contains("already settles", tool.Definition.Description, StringComparison.Ordinal);
        var questions = tool.Definition.ParametersSchema.GetProperty("properties").GetProperty("questions");
        Assert.Equal(1, questions.GetProperty("minItems").GetInt32());
        Assert.Equal(4, questions.GetProperty("maxItems").GetInt32());
    }

    [Fact]
    public void Examples_ParseAndPassThePlanChecks_RPL030()
    {
        var spec = SpecDocument.Parse(PlannerPrompt.ExampleSpec.ReplaceLineEndings("\n"));
        Assert.True(spec.IsSuccess, spec.IsSuccess ? "" : spec.Error.ToString());
        var tasks = TaskSet.Parse([("T01.md", PlannerPrompt.ExampleTask.ReplaceLineEndings("\n"))]);
        Assert.Empty(tasks.Problems);
        var report = PlanCheck.Run(spec.Value, tasks);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
    }

    [GeneratedRegex(@"\b[A-Z][A-Z_-]{2,}\b")]
    private static partial Regex CapsWord();
}
