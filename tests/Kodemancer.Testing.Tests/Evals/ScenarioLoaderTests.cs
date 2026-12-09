using Kodemancer.Testing.Evals;

namespace Kodemancer.Testing.Tests.Evals;

public sealed class ScenarioLoaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("scenario-loader-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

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

    private string Write(string name, string json)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void LoadDirectory_RepoScenarios_LoadAndValidate()
    {
        var result = ScenarioLoader.LoadDirectory(RepoScenariosDir());

        Assert.True(result.IsSuccess, result.IsSuccess ? "" : string.Join("\n", result.Error.Problems));
        var scenarios = result.Value;
        Assert.True(scenarios.Count >= 10);
        Assert.Equal(scenarios.Count, scenarios.Select(s => s.Id).Distinct().Count());
        Assert.True(scenarios.Count(s => s.Requires.Count == 0) >= 3);
        Assert.All(scenarios.Where(s => s.Requires.Count > 0), s => Assert.Contains("agent-loop", s.Requires));
    }

    [Fact]
    public async Task RunAllAsync_RepoScenarios_RunnableOnesPass()
    {
        var scenarios = ScenarioLoader.LoadDirectory(RepoScenariosDir()).Value;
        var root = Path.Combine(_dir, "runs");
        Directory.CreateDirectory(root);

        var report = await new EvalRunner(new ScriptedWriteRunner(), root).RunAllAsync(scenarios, CancellationToken.None);

        Assert.True(report.Passed >= 3, report.ToJson());
        Assert.Equal(0, report.Failed);
        Assert.Equal(scenarios.Count - report.Passed, report.Skipped);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public void LoadFile_ToolPlaceholder_BecomesTheLauncherInTurnsChecksAndProof()
    {
        var path = Path.Combine(RepoScenariosDir(), "005-rename-symbol-across-files.json");
        // Windows where only `py -3` answers (python3/python are Store aliases: non-zero, no output).
        var tools = new ToolResolver((exe, args) => exe == "py" ? (0, "Python 3.13.0") : (9009, ""), "windows");

        var scenario = ScenarioLoader.LoadFile(path, tools).Value;

        Assert.Equal(["py -3 -m unittest discover -s tests -t ."], scenario.Proof);
        Assert.Empty(scenario.MissingTools);
        var check = Assert.Single(scenario.Checks.OfType<EvalCheck.CommandExitsZero>());
        Assert.Equal("py", check.Command);
        Assert.Equal(["-3", "-m", "unittest", "discover", "-s", "tests", "-t", "."], check.Args);
        var commands = scenario.Script!.Turns.OfType<Kodemancer.Testing.Fakes.ScriptedTurn.Respond>()
            .SelectMany(t => t.Response.Message.ToolCalls).Where(c => c.Name == "run_command").Select(c => c.ArgumentsJson).ToList();
        Assert.NotEmpty(commands);
        Assert.All(commands, c => Assert.Contains("py -3 -m unittest", c, StringComparison.Ordinal));
    }

    [Fact]
    public void LoadDirectory_RepoScenarios_UseThePlaceholderNotAHardCodedPython()
    {
        foreach (var file in Directory.EnumerateFiles(RepoScenariosDir(), "*.json"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("\"python3 -m", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"command\": \"python3\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{python}", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LoadFile_SeedDirectory_ReadsFilesRelativeToScenario()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "seed", "src"));
        File.WriteAllText(Path.Combine(_dir, "seed", "src", "a.py"), "x = 1\n");
        var path = Write("s.json", """
            {"id":"s","description":"d","prompt":"p","seed":{"dir":"seed"},
             "turns":[{"text":"done"}],"checks":[{"kind":"file_exists","path":"src/a.py"}]}
            """);

        var result = ScenarioLoader.LoadFile(path);

        Assert.True(result.IsSuccess);
        Assert.Equal("x = 1\n", result.Value.SeedFiles["src/a.py"]);
    }

    [Fact]
    public void LoadFile_InvalidScenario_ListsProblems()
    {
        var path = Write("bad.json", """
            {"id":"","prompt":"","seed":{"files":{"../x":"a"}},
             "turns":[{"error":{"kind":"bogus"}}],"checks":[{"kind":"nope"}]}
            """);

        var result = ScenarioLoader.LoadFile(path);

        Assert.False(result.IsSuccess);
        var problems = string.Join("\n", result.Error.Problems);
        Assert.Contains("id", problems, StringComparison.Ordinal);
        Assert.Contains("prompt", problems, StringComparison.Ordinal);
        Assert.Contains("../x", problems, StringComparison.Ordinal);
        Assert.Contains("bogus", problems, StringComparison.Ordinal);
        Assert.Contains("nope", problems, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFile_MalformedJson_ReturnsError()
    {
        var result = ScenarioLoader.LoadFile(Write("broken.json", "{ not json"));

        Assert.False(result.IsSuccess);
        Assert.Contains("json", result.Error.Problems[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LoadDirectory_DuplicateIds_ReturnsError()
    {
        const string json = """
            {"id":"dup","description":"d","prompt":"p","turns":[{"text":"ok"}],
             "checks":[{"kind":"file_exists","path":"a"}]}
            """;
        Write("a.json", json);
        Write("b.json", json);

        var result = ScenarioLoader.LoadDirectory(_dir);

        Assert.False(result.IsSuccess);
        Assert.Contains("dup", result.Error.Problems[0], StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFile_InvalidTestCountPatternOrFiles_ListsProblems()
    {
        var path = Write("regex.json", """
            {"id":"r","prompt":"p","turns":[{"text":"done"}],
             "checks":[{"kind":"test_count","files":"*.py","pattern":"(unclosed","min":1},
                       {"kind":"test_count","files":"../*.py","pattern":"x","min":1}]}
            """);

        var result = ScenarioLoader.LoadFile(path);

        Assert.False(result.IsSuccess);
        var problems = string.Join("\n", result.Error.Problems);
        Assert.Contains("invalid test_count pattern: (unclosed", problems, StringComparison.Ordinal);
        Assert.Contains("test_count files must be a file name pattern: ../*.py", problems, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFile_TestCountMax_LoadsBound()
    {
        var path = Write("max.json", """
            {"id":"m","prompt":"p","turns":[{"text":"done"}],
             "checks":[{"kind":"test_count","files":"*.py","pattern":"x","min":1,"max":2}]}
            """);

        var result = ScenarioLoader.LoadFile(path);

        Assert.True(result.IsSuccess, result.IsSuccess ? "" : string.Join("\n", result.Error.Problems));
        Assert.Equal(new EvalCheck.TestCount("*.py", "x", 1, 2), Assert.Single(result.Value.Checks));
    }

    [Fact]
    public void LoadFile_TestCountMaxBelowMin_IsRejected()
    {
        var path = Write("maxlow.json", """
            {"id":"m","prompt":"p","turns":[{"text":"done"}],
             "checks":[{"kind":"test_count","files":"*.py","pattern":"x","min":2,"max":1}]}
            """);

        Assert.False(ScenarioLoader.LoadFile(path).IsSuccess);
    }

    [Fact]
    public async Task Scenario008_DuplicateCheck_FailsOnSeedAndPassesOnScriptedSolution()
    {
        var scenario = ScenarioLoader.LoadFile(Path.Combine(RepoScenariosDir(), "008-extract-duplicated-logic.json")).Value;
        var fileChecks = scenario.Checks.Where(c => c is not EvalCheck.CommandExitsZero).ToArray();
        var workspace = Path.Combine(_dir, "ws008");
        foreach (var (rel, content) in scenario.SeedFiles)
        {
            var full = Path.Combine(workspace, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        var onSeed = await Evaluate(fileChecks, workspace);
        foreach (var call in scenario.Script!.Turns.OfType<Kodemancer.Testing.Fakes.ScriptedTurn.Respond>()
                     .SelectMany(t => t.Response.Message.ToolCalls).Where(c => c.Name == "write_file"))
        {
            using var args = System.Text.Json.JsonDocument.Parse(call.ArgumentsJson);
            File.WriteAllText(Path.Combine(workspace, args.RootElement.GetProperty("path").GetString()!),
                args.RootElement.GetProperty("content").GetString());
        }
        var onSolution = await Evaluate(fileChecks, workspace);

        Assert.False(onSeed.Single(c => c.Kind == "test_count").Passed);
        Assert.All(onSolution, c => Assert.True(c.Passed, c.Detail));
    }

    private static async Task<List<CheckResult>> Evaluate(IEnumerable<EvalCheck> checks, string workspace)
    {
        var results = new List<CheckResult>();
        foreach (var check in checks)
        {
            results.Add(await CheckEvaluator.EvaluateAsync(check, workspace, CancellationToken.None));
        }
        return results;
    }
}
