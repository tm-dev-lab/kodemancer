using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Evals;

/// <summary>The eval set on the fake provider through the real loop and tools (M1-07).</summary>
public sealed class LoopAgentRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loop-runner-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string RepoScenariosDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kodemancer.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "evals", "scenarios");
    }

    [Fact]
    public async Task RunAllAsync_RepoScenarios_AllRunnableOnesPass()
    {
        var scenarios = ScenarioLoader.LoadDirectory(RepoScenariosDir()).Value;
        var runner = new LoopAgentRunner();

        var report = await new EvalRunner(runner, _root).RunAllAsync(scenarios, CancellationToken.None);

        Assert.Equal(0, report.Failed);
        Assert.True(report.Passed >= 4, report.ToJson());
        // Only the Python scenarios may be skipped, and only where no working python3 exists.
        var expectedSkips = runner.Capabilities.Contains(LoopAgentRunner.PythonCapability)
            ? 0
            : scenarios.Count(s => s.Requires.Contains(LoopAgentRunner.PythonCapability));
        Assert.Equal(expectedSkips, report.Skipped);
        Assert.All(report.Results.Where(r => r.Status == EvalStatus.Passed), r => Assert.True(r.Steps >= 2));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public async Task RunAsync_OverwriteWithoutRead_IsRefusedByTheRealTools_LTP045()
    {
        var scenario = new EvalScenario
        {
            Id = "blind-write",
            Prompt = "Replace a.txt",
            SeedFiles = new Dictionary<string, string> { ["a.txt"] = "old" },
            Script = FakeScript.Create().ToolCall("write_file", new { path = "a.txt", content = "new" }).Text("done"),
            Checks = [new EvalCheck.FileContains("a.txt", "new")],
        };

        var result = await new EvalRunner(new LoopAgentRunner(), _root).RunAsync(scenario, CancellationToken.None);

        Assert.Equal(EvalStatus.Failed, result.Status);
        Assert.Null(result.RunError);
    }

    [Fact]
    public async Task RunAsync_CommandOffTheAllowlist_IsDeniedWithoutAHuman()
    {
        var script = FakeScript.Create().ToolCall("run_command", new { command = "dotnet --info" }).Text("done");
        var backend = script.Build();
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws")).FullName;

        var run = await new LoopAgentRunner().RunAsync("t", workspace, backend, CancellationToken.None);

        Assert.Null(run.Error);
        var result = backend.Requests[1].Messages[^1].Parts.OfType<Core.Models.ToolResultPart>().Single();
        Assert.StartsWith("error: command not permitted", result.Content, StringComparison.Ordinal);
        Directory.Delete(workspace, recursive: true);
    }

    [Fact]
    public async Task RunAsync_ScriptRunsOut_ReportsTheStopCode()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws2")).FullName;

        var run = await new LoopAgentRunner().RunAsync("t", workspace, new FakeModelBackend([]), CancellationToken.None);

        Assert.Equal("provider_error", run.Error);
        Directory.Delete(workspace, recursive: true);
    }
}
