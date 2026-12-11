using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Core.Tests.Delivery.Plan;

/// <summary>M3-22c: the scope check on the owner's real plan (tests/fixtures/plans/owner-run-001) and its false positives.</summary>
public sealed class ScopeCiteCheckTests
{
    internal const string OwnerPlan = "tests/fixtures/plans/owner-run-001";

    /// <summary>The owner's spec and six task files, as the planner wrote them.</summary>
    internal static (SpecDocument Spec, TaskSet Tasks) Owner()
    {
        var dir = FixtureRepo.SourcePath(OwnerPlan);
        var spec = SpecDocument.Parse(File.ReadAllText(Path.Combine(dir, "spec.md"))).Value;
        var files = Directory.GetFiles(Path.Combine(dir, "tasks"), "*.md").Order(StringComparer.Ordinal)
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
        return (spec, TaskSet.Parse(files));
    }

    private static List<PlanIssue> Cites(TaskDocument task, IgnoredPaths? ignored = null) =>
        ScopeCiteCheck.Run(task, ignored ?? IgnoredPaths.Generic).ToList();

    [Fact]
    public void Run_OwnersPlanWithNoGitIgnore_NoScopeWarning_M3_22c()
    {
        var (spec, tasks) = Owner();
        Assert.Empty(tasks.Problems);
        Assert.Equal(6, tasks.Tasks.Count);

        var report = PlanCheck.Run(spec, tasks);

        // Before M3-22c: T01 cited src/, dist/, tests/ and node_modules/, T06 cited /api/ (five lines, no file named).
        Assert.True(report.CanApprove);
        Assert.DoesNotContain(report.Warnings, w => w.Code == PlanCodes.ScopeCite);
    }

    [Fact]
    public void Run_BuildOutputFolders_NeverCounted_RPL031()
    {
        var task = PlanCheckTests.Task("T1", scope: ["src/**"], criteria: ["Builds into dist/ and bin/Release/app.dll", "Leaves node_modules/ and obj/ alone"]);
        Assert.Empty(Cites(task));
    }

    [Fact]
    public void Run_ProjectGitIgnore_LeavesItsPathsOut_RPL031()
    {
        var task = PlanCheckTests.Task("T1", scope: ["src/**"], criteria: ["Writes reports/out.csv and logs/run.log and docs/a.md"]);
        var ignored = IgnoredPaths.From(["# output", "/reports/", "*.log", "!keep.log", ""]);

        var cite = Assert.Single(Cites(task, ignored));
        Assert.Equal("docs/a.md", cite.Path);
    }

    [Fact]
    public void Run_SentenceNamingGitIgnore_ItsOtherPathsAreWhatItIgnores_RPL031()
    {
        var task = PlanCheckTests.Task("T1", scope: [".gitignore"], criteria: ["The .gitignore ignores tmp/ and secrets/local.json."]);
        Assert.Empty(Cites(task));
    }

    [Fact]
    public void Run_FolderHoldingScopedFiles_IsCovered_M3_22c()
    {
        var task = PlanCheckTests.Task("T1", scope: ["src/index.ts", "./tests/app.test.ts"], criteria: ["Compiles src/ and runs tests/", "Touches docs/"]);
        var cite = Assert.Single(Cites(task));
        Assert.Equal("docs/", cite.Path);
    }

    [Fact]
    public void Run_RootedRoute_IsNotARepositoryPath_M3_22c()
    {
        var task = PlanCheckTests.Task("T1", scope: ["README.md"], criteria: ["Lists the routes under /api/ and /static/app.js"]);
        Assert.Empty(Cites(task));
    }

    [Fact]
    public void Run_RealGap_NamesThePath_M3_22c()
    {
        var task = PlanCheckTests.Task("T6", scope: ["README.md"], criteria: ["Updates package.json with a docs script"]);
        var cite = Assert.Single(Cites(task));
        Assert.Equal("package.json", cite.Path);
        Assert.Equal("T6", cite.TaskId);
        Assert.Equal(PlanCodes.ScopeCite, cite.Code);
    }

    [Fact]
    public void ForRepository_ReadsTheRootGitIgnore_AndFallsBackToTheGenericList()
    {
        var root = Directory.CreateTempSubdirectory("km-ignored-").FullName;
        try
        {
            Assert.True(IgnoredPaths.ForRepository(root).Contains("dist/"));
            Assert.False(IgnoredPaths.ForRepository(root).Contains("generated/"));
            File.WriteAllText(Path.Combine(root, ".gitignore"), "generated/\n");
            Assert.True(IgnoredPaths.ForRepository(root).Contains("generated/"));
            Assert.True(IgnoredPaths.ForRepository(root).Contains("src/generated/x.ts"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
