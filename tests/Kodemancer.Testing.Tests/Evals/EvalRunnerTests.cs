using System.Text.Json;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Evals;

public sealed class EvalRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("eval-runner-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static EvalScenario Scenario(FakeScript script, params EvalCheck[] checks) => new()
    {
        Id = "s1",
        Description = "write a file",
        Prompt = "Create hello.txt",
        SeedFiles = new Dictionary<string, string> { ["README.md"] = "seed" },
        Script = script,
        Checks = checks,
    };

    private EvalRunner Runner() => new(new ScriptedWriteRunner(), _root);

    [Fact]
    public async Task RunAsync_AllChecksPass_ScoresPass()
    {
        var script = FakeScript.Create()
            .ToolCall("write_file", new { path = "src/hello.txt", content = "hello world" })
            .Text("done");
        var scenario = Scenario(script,
            new EvalCheck.FileExists("src/hello.txt"),
            new EvalCheck.FileExists("README.md"),
            new EvalCheck.FileContains("src/hello.txt", "world"),
            new EvalCheck.FileNotContains("src/hello.txt", "bye"),
            new EvalCheck.TestCount("*.txt", "hello", 1));

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.Equal(EvalStatus.Passed, result.Status);
        Assert.All(result.Checks, c => Assert.True(c.Passed, c.Detail));
        Assert.Equal(2, result.Steps);
        Assert.Equal(FakeScript.DefaultUsage + FakeScript.DefaultUsage, result.Usage);
        Assert.Equal(1.0, result.Score);
    }

    [Fact]
    public async Task RunAsync_FailingCheck_ScoresFailWithPartialScore()
    {
        var script = FakeScript.Create().ToolCall("write_file", new { path = "a.txt", content = "x" }).Text("done");
        var scenario = Scenario(script,
            new EvalCheck.FileExists("a.txt"),
            new EvalCheck.FileContains("a.txt", "missing"));

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.Equal(EvalStatus.Failed, result.Status);
        Assert.True(result.Checks[0].Passed);
        Assert.False(result.Checks[1].Passed);
        Assert.Equal(0.5, result.Score);
    }

    [Fact]
    public async Task RunAsync_PathEscapingWorkspace_IsRejected()
    {
        var script = FakeScript.Create().ToolCall("write_file", new { path = "../escape.txt", content = "x" }).Text("done");
        var scenario = Scenario(script, new EvalCheck.FileExists("README.md"));

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
        Assert.Equal(EvalStatus.Passed, result.Status);
    }

    [Fact]
    public async Task RunAsync_ProviderError_FailsScenario()
    {
        var script = FakeScript.Create().Error(new Core.Models.ProviderError.Timeout());
        var scenario = Scenario(script, new EvalCheck.FileExists("README.md"));

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.Equal(EvalStatus.Failed, result.Status);
        Assert.Contains("Timeout", result.RunError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_CommandCheck_UsesExitCode()
    {
        var scenario = Scenario(FakeScript.Create().Text("done"),
            new EvalCheck.CommandExitsZero("dotnet", ["--version"]),
            new EvalCheck.CommandExitsZero("dotnet", ["no-such-command-xyz"]));

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.True(result.Checks[0].Passed, result.Checks[0].Detail);
        Assert.False(result.Checks[1].Passed);
    }

    [Fact]
    public async Task RunAsync_RequiresMissingCapability_IsSkipped()
    {
        var scenario = Scenario(FakeScript.Create().Text("done"), new EvalCheck.FileExists("README.md")) with
        {
            Requires = ["agent-loop"],
        };

        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.Equal(EvalStatus.Skipped, result.Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public async Task RunAsync_AfterScenario_DeletesTempWorkspace()
    {
        var passing = Scenario(FakeScript.Create().Text("done"), new EvalCheck.FileExists("README.md"));
        var failing = Scenario(FakeScript.Create().Error(new Core.Models.ProviderError.Timeout()), new EvalCheck.FileExists("x"));

        await Runner().RunAsync(passing, CancellationToken.None);
        await Runner().RunAsync(failing, CancellationToken.None);

        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void DefaultTempRoot_FollowsTmpdir()
    {
        Assert.StartsWith(Path.GetTempPath(), EvalRunner.DefaultTempRoot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAllAsync_Report_SerializesToJson()
    {
        var ok = Scenario(FakeScript.Create().Text("done"), new EvalCheck.FileExists("README.md"));
        var bad = ok with { Id = "s2", Script = FakeScript.Create().Text("done"), Checks = [new EvalCheck.FileExists("nope")] };
        var skipped = ok with { Id = "s3", Requires = ["agent-loop"] };

        var report = await Runner().RunAllAsync([ok, bad, skipped], CancellationToken.None);
        using var json = JsonDocument.Parse(report.ToJson());

        Assert.Equal(1, report.Passed);
        Assert.Equal(1, report.Failed);
        Assert.Equal(1, report.Skipped);
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("passed").GetInt32());
        var first = root.GetProperty("results")[0];
        Assert.Equal("s1", first.GetProperty("id").GetString());
        Assert.Equal("passed", first.GetProperty("status").GetString());
        Assert.True(first.GetProperty("checks")[0].GetProperty("passed").GetBoolean());
        Assert.True(first.GetProperty("usage").GetProperty("promptTokens").GetUInt32() > 0);
    }

    [Fact]
    public async Task RunAsync_WriteFileOntoDirectory_ReturnsErrorToolResult()
    {
        // LTP-008: a failed write is an error tool result, not a harness crash.
        var script = FakeScript.Create().ToolCall("write_file", new { path = "docs", content = "x" }).Text("done");
        var backend = script.Build();
        var scenario = Scenario(script, new EvalCheck.FileExists("README.md")) with
        {
            SeedFiles = new Dictionary<string, string> { ["README.md"] = "seed", ["docs/a.md"] = "a" },
        };
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws")).FullName;
        Directory.CreateDirectory(Path.Combine(workspace, "docs"));

        var run = await new ScriptedWriteRunner().RunAsync("p", workspace, backend, CancellationToken.None);
        var result = await Runner().RunAsync(scenario, CancellationToken.None);

        Assert.Null(run.Error);
        var toolResult = backend.Requests[1].Messages[^1].Parts.OfType<Core.Models.ToolResultPart>().Single();
        Assert.True(toolResult.IsError);
        Assert.StartsWith("write failed", toolResult.Content, StringComparison.Ordinal);
        Assert.Equal(EvalStatus.Passed, result.Status);
        Directory.Delete(workspace, recursive: true);
    }
}
