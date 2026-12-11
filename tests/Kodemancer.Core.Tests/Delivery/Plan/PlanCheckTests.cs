using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;

namespace Kodemancer.Core.Tests.Delivery.Plan;

public sealed class PlanCheckTests
{
    internal static TaskDocument Task(string id, string[]? deps = null, string[]? scope = null, string[]? proof = null,
        string[]? criteria = null, string[]? covers = null, string objective = "Do it.") =>
        new(id, "Title " + id, deps ?? [], scope ?? ["src/**"], TaskTier.Normal, [], proof ?? ["dotnet build"], covers ?? ["G1"],
            objective, criteria ?? ["It works."], []);

    internal static SpecDocument Spec(int globals = 1) =>
        new("S1", "Spec", SpecStatus.AwaitingApproval, "c", "a", "s",
            Enumerable.Range(1, globals).Select(i => new GlobalCriterion("G" + i, "g")).ToList(), []);

    private static PlanReport Run(params TaskDocument[] tasks) => PlanCheck.Run(Spec(), new TaskSet(tasks, []));

    [Fact]
    public void CompareIds_NumbersCompareAsNumbers_DLV010()
    {
        Assert.True(PlanOrder.CompareIds("T9", "T10") < 0);
        Assert.True(PlanOrder.CompareIds("A2", "T1") < 0);
        Assert.True(PlanOrder.CompareIds("T02", "T10") < 0);
        Assert.True(PlanOrder.CompareIds("T", "T1") < 0);
    }

    [Fact]
    public void Run_TiesFollowTheIdAndNumbersCompareAsNumbers_DLV010()
    {
        var report = Run(Task("T10"), Task("T9"), Task("T2", deps: ["T10"]), Task("T1", deps: ["T2"]));
        Assert.True(report.CanApprove);
        Assert.Equal(["T9", "T10", "T2", "T1"], report.Order);
    }

    [Fact]
    public void Run_UnknownDependency_IsDependencyMissing_DLV011()
    {
        var report = Run(Task("T1", deps: ["T7"]));
        Assert.Equal(PlanCodes.DependencyMissing, Assert.Single(report.Errors).Code);
        Assert.Empty(report.Order);
    }

    [Fact]
    public void Run_ACycleHasNoOrderAndReportsOnlyItsMembers_DLV011()
    {
        var report = Run(Task("T1", deps: ["T3"]), Task("T2", deps: ["T1"]), Task("T3", deps: ["T2"]), Task("T4", deps: ["T1"]), Task("T5", deps: ["T5"]));
        Assert.Empty(report.Order);
        Assert.All(report.Errors, e => Assert.Equal(PlanCodes.DependencyCycle, e.Code));
        Assert.Equal(2, report.Errors.Count);
        Assert.Contains("T1, T2, T3", report.Errors[0].Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("T4", report.Errors[0].Detail, StringComparison.Ordinal);
        Assert.Equal("T5", report.Errors[1].TaskId);
    }

    [Fact]
    public void Run_SixCountedCriteria_IsTooLarge_RPL018()
    {
        Assert.True(Run(Task("T1", criteria: ["a", "b", "c", "d", "e"])).CanApprove);
        Assert.Equal(PlanCodes.TooLarge, Assert.Single(Run(Task("T1", criteria: ["a", "b", "c", "d", "e", "f"])).Errors).Code);
        var longOne = string.Join(' ', Enumerable.Repeat("word", 61));
        Assert.Equal(2, PlanCheck.CountCriterion(longOne));
        Assert.Equal(PlanCodes.TooLarge, Assert.Single(Run(Task("T1", criteria: [longOne, "b", "c", "d", "e"])).Errors).Code);
    }

    [Theory]
    [InlineData(".kodemancer/**", true)]
    [InlineData("./.git/hooks/*", true)]
    [InlineData(".KODEMANCER/state/x.json", true)]
    [InlineData("src/.git/config", true)]
    [InlineData(".k*/**", true)]
    [InlineData("*.git/**", true)]
    [InlineData("*.kodemancer/**", true)]
    [InlineData("*kodemancer/**", true)]
    [InlineData("*.cs", false)]
    [InlineData("docs/*.*", false)]
    [InlineData("*.*", false)]
    [InlineData("src/*t", false)]
    [InlineData(".kodemancer", true)]
    [InlineData("src/.GIT", true)]
    [InlineData("**", false)]
    [InlineData("src/**", false)]
    [InlineData(".github/workflows/*.yml", false)]
    public void CoversReserved_AppAndGitFolders(string glob, bool expected) =>
        Assert.Equal(expected, PlanCheck.CoversReserved(glob));

    [Fact]
    public void Run_ScopeOnReservedFolder_IsAnError()
    {
        var report = Run(Task("T1", scope: ["src/**", ".kodemancer/specs/**"]));
        Assert.Equal(PlanCodes.ScopeReserved, Assert.Single(report.Errors).Code);
    }

    [Theory]
    [InlineData("dotnet build && dotnet test", PlanCodes.ProofShellOperator)]
    [InlineData("bash -c \"make test\"", PlanCodes.ProofShellWrapper)]
    [InlineData("sudo make test", PlanCodes.ProofDenied)]
    [InlineData("dotnet \"unterminated", PlanCodes.ProofInvalid)]
    public void Run_BadProofEntry_UsesTheRunnerChecks_M2_06(string entry, string code)
    {
        var report = Run(Task("T1", proof: ["dotnet build", entry]));
        Assert.Equal(code, Assert.Single(report.Errors).Code);
    }

    [Fact]
    public void Run_TooComplexProof_IsRefused_M2_22()
    {
        var entry = string.Join(' ', Enumerable.Repeat("env", 150)) + " make";
        Assert.Equal(PlanCodes.ProofTooComplex, Assert.Single(Run(Task("T1", proof: [entry])).Errors).Code);
    }

    [Fact]
    public void Run_CitesOutsideScope_IsOnlyAWarning_RPL030_RPL031()
    {
        var task = Task("T1", scope: ["src/**"], objective: "Edit `src/a.cs` and docs/README.md.",
            criteria: ["Returns application/json from https://x.io/a.json", "Uses clojure.Test and lib/*.cs and pkg@1.2.3", "Touches assets/"]);
        var report = Run(task);
        Assert.True(report.CanApprove);
        var cites = report.Warnings.Where(w => w.Code == PlanCodes.ScopeCite).Select(w => w.Detail).ToList();
        Assert.Equal(2, cites.Count);
        Assert.Contains(cites, c => c.Contains("docs/README.md", StringComparison.Ordinal));
        Assert.Contains(cites, c => c.Contains("assets/", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_CitesToolNames_AreNotPathCitations_M325()
    {
        var task = Task("T1", scope: ["src/**"], objective: "Use Node.js 22 and socket.io with Vue.js; keep Program.cs as is.",
            criteria: ["Runs under `node.js` and Next.js", "Updates web/app.js"]);
        var cites = Run(task).Warnings.Where(w => w.Code == PlanCodes.ScopeCite).Select(w => w.Detail).ToList();
        Assert.Equal(2, cites.Count);
        Assert.Contains(cites, c => c.Contains("`Program.cs`", StringComparison.Ordinal));
        Assert.Contains(cites, c => c.Contains("web/app.js", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_CoverageGaps_AreWarnings_DLV091()
    {
        var report = PlanCheck.Run(Spec(globals: 2), new TaskSet([Task("T1", covers: ["G1", "G9"])], []));
        Assert.True(report.CanApprove);
        Assert.Contains(report.Warnings, w => w.Code == PlanCodes.Uncovered && w.Detail.Contains("G2", StringComparison.Ordinal));
        Assert.Contains(report.Warnings, w => w.Code == PlanCodes.UnknownCover && w.Detail.Contains("G9", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_ParseProblemsAndEmptyPlans_AreErrors()
    {
        var problem = new TaskFileProblem("T2.md", new DeliveryError(DeliveryCodes.EmptyProof, "no proof"));
        Assert.Equal(DeliveryCodes.EmptyProof, Assert.Single(PlanCheck.Run(Spec(), new TaskSet([Task("T1")], [problem])).Errors).Code);
        Assert.Equal(PlanCodes.NoTasks, Assert.Single(PlanCheck.Run(Spec(), new TaskSet([], [])).Errors).Code);
    }
}
