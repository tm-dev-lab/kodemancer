using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Evals;

/// <summary>The generic tool resolver: scenario data decides; the harness knows no tool by name.</summary>
public sealed class ToolResolverTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tool-resolver-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly ToolSpec Lang = new("lang", @"^Lang 3\.", [
        new ToolProbe(["lang3"], ["--version"]),
        new ToolProbe(["lang"], ["--version"]),
        new ToolProbe(["ln", "-3"], ["--version"], "windows"),
    ]);

    /// <summary>M1-18c: a proof command ran: through the shell helper on Windows; elsewhere past the gate to the coded "no helper" error.</summary>
    private static bool ProofRan(string result) => OperatingSystem.IsWindows()
        ? result.StartsWith("exit: 0", StringComparison.Ordinal)
        : result.StartsWith("error: shell_unavailable: ", StringComparison.Ordinal);

    private static ProbeRunner Machine(Dictionary<string, (int, string)?> answers, List<string>? calls = null) => (exe, args) =>
    {
        var key = string.Join(' ', args.Prepend(exe));
        calls?.Add(key);
        return answers.GetValueOrDefault(key);
    };

    [Fact]
    public void Resolve_FirstMatchingProbe_WinsInOrder()
    {
        var calls = new List<string>();
        var resolver = new ToolResolver(Machine(new() { ["lang3 --version"] = (0, "Lang 3.12"), ["lang --version"] = (0, "Lang 3.11") }, calls), "linux");

        var found = resolver.Resolve(Lang);

        Assert.Equal("lang3", found.Display);
        Assert.Equal(["lang3 --version"], calls);
    }

    [Fact]
    public void Resolve_NonZeroSilentOrWrongVersion_AreFailedProbes_WindowsProbeUsed()
    {
        var resolver = new ToolResolver(Machine(new()
        {
            ["lang3 --version"] = (9009, ""), // store-alias style: non-zero, no output
            ["lang --version"] = (0, "Lang 2.7"),
            ["ln -3 --version"] = (0, "Lang 3.13"),
        }), "windows");

        var found = resolver.Resolve(Lang);

        Assert.Equal(["ln", "-3"], found.Run);
        Assert.Equal("ln -3", found.Display);
    }

    [Fact]
    public void Resolve_OsFilter_SkipsProbesForOtherOs()
    {
        var calls = new List<string>();
        var resolver = new ToolResolver(Machine(new() { ["ln -3 --version"] = (0, "Lang 3.13") }, calls), "linux");

        var found = resolver.Resolve(Lang);

        Assert.False(found.Found);
        Assert.DoesNotContain("ln -3 --version", calls);
        Assert.Equal("lang3 --version, lang --version", found.TriedText);
    }

    [Fact]
    public void Resolve_NoMatch_ReportsTheProbesTried()
    {
        var resolver = new ToolResolver(Machine(new() { ["lang3 --version"] = (0, ""), ["lang --version"] = null }), "windows");

        var found = resolver.Resolve(Lang);

        Assert.Null(found.Run);
        Assert.Equal(["lang3 --version", "lang --version", "ln -3 --version"], found.Tried);
    }

    [Fact]
    public void Resolve_SameSpecTwice_ProbesOnce()
    {
        var calls = new List<string>();
        var resolver = new ToolResolver(Machine(new() { ["lang3 --version"] = (0, "Lang 3.12") }, calls), "linux");
        var copy = Lang with { Probes = [.. Lang.Probes] };

        resolver.Resolve(Lang);
        resolver.Resolve(copy);

        Assert.Single(calls);
    }

    private string Scenario(string tools, string extra = "")
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{\"id\":\"s\",\"prompt\":\"p {tool:lang}\"," + extra + "\"tools\":" + tools
            + ",\"turns\":[{\"text\":\"t\"}],\"checks\":[{\"kind\":\"command_exits_zero\",\"command\":\"{tool:lang}\",\"args\":[\"x\"]}]}");
        return path;
    }

    private const string GoodTools = """[{"id":"lang","expect":"^Lang 3\\.","probes":[{"run":["lang3"],"check":["--version"]}]}]""";

    [Theory]
    [InlineData("""[{"id":"lang","expect":"(","probes":[{"run":["lang3"]}]}]""", "invalid expect pattern")]
    [InlineData("""[{"id":"lang","expect":"x","probes":[]}]""", "probes must not be empty")]
    [InlineData("""[{"id":"lang","expect":"x","probes":[{"run":[]}]}]""", "non-empty run")]
    [InlineData("""[{"id":"lang","expect":"x","probes":[{"run":["a"],"os":"beos"}]}]""", "unknown os")]
    [InlineData("""[{"expect":"x","probes":[{"run":["a"]}]}]""", "tool id is required")]
    [InlineData("""[{"id":"other","expect":"x","probes":[{"run":["a"]}]}]""", "unknown tool placeholder: {tool:lang}")]
    [InlineData("\"nope\"", "invalid json")]
    [InlineData("[{\"id\":\"lang\",\"expect\":\"x\",\"probes\":\"nope\"}]", "invalid json")]
    public void LoadFile_BadToolsBlock_IsALoadErrorNotACrash(string tools, string problem)
    {
        var result = ScenarioLoader.LoadFile(Scenario(tools), new ToolResolver((_, _) => null, "linux"));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Error.Problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void LoadFile_MissingTool_LoadsAndIsSkipped()
    {
        var scenario = ScenarioLoader.LoadFile(Scenario(GoodTools), new ToolResolver((_, _) => null, "linux")).Value;

        var missing = Assert.Single(scenario.MissingTools);
        Assert.Equal("lang", missing.Id);
        Assert.Equal("lang3 --version", missing.TriedText);
    }

    [Fact]
    public void LoadFile_ProofWithPlaceholder_IsResolved_AndManyAreAccepted()
    {
        var tools = new ToolResolver((exe, _) => exe == "lang3" ? (0, "Lang 3.1") : null, "linux");

        var one = ScenarioLoader.LoadFile(Scenario(GoodTools, "\"proof\":[\"{tool:lang} -m t\"],"), tools).Value;
        var two = ScenarioLoader.LoadFile(Scenario(GoodTools, "\"proof\":[\"a\",\"b\"],"), tools);
        var none = ScenarioLoader.LoadFile(Scenario(GoodTools), tools).Value;

        Assert.Equal(["lang3 -m t"], one.Proof);
        Assert.Equal("p lang3", one.Prompt);
        Assert.Equal(["a", "b"], two.Value.Proof);
        Assert.Empty(none.Proof);
    }

    [Theory]
    [InlineData("py -3 -m unittest discover -s tests -t .")]
    [InlineData("python3 -m unittest discover -s tests -t .")]
    public void Evaluate_InterpreterUnderAnAllowPattern_IsNeverAllow_LTP070(string command)
    {
        // Why the eval grants the proof command (LTP-074 a) instead of allowlist patterns.
        var policy = new CommandPolicy(["py -3 -m unittest *", "python3 -m unittest *"]);

        Assert.NotEqual(Verdict.Allow, CommandEvaluator.Evaluate(CommandTokenizer.Tokenize(command).Value, policy, AgentRole.Developer, windows: true).Verdict);
    }

    [Fact]
    public void SystemPromptFor_NamesTheProofCommands()
    {
        Assert.Equal(LoopAgentRunner.BaseSystemPrompt, LoopAgentRunner.SystemPromptFor([]));
        Assert.Contains("Prove the change with exactly `lang3 -m t`", LoopAgentRunner.SystemPromptFor(["lang3 -m t"]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ProofCommand_RunsWithoutAPrompt_OtherCommandsDenied()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_dir, "ws")).FullName;
        var proof = "dotnet --version";
        var backend = FakeScript.Create()
            .ToolCall("run_command", new { command = proof })
            .ToolCall("run_command", new { command = "dotnet --info" })
            .Text("done").Build();

        await new LoopAgentRunner().RunAsync("t", workspace, backend, [proof], CancellationToken.None);

        string Result(int request) => backend.Requests[request].Messages[^1].Parts.OfType<ToolResultPart>().Single().Content;
        Assert.True(ProofRan(Result(1)), Result(1));
        Assert.StartsWith("error: command not permitted", Result(2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_TwoProofCommands_BothRunWithoutAPrompt_AThirdIsDenied_LTP074()
    {
        // BLUEPRINT principle 9: any number of proof commands per run, each by exact grant key.
        var workspace = Directory.CreateDirectory(Path.Combine(_dir, "ws2")).FullName;
        var backend = FakeScript.Create()
            .ToolCall("run_command", new { command = "dotnet --version" })
            .ToolCall("run_command", new { command = "dotnet --list-sdks" })
            .ToolCall("run_command", new { command = "dotnet --info" })
            .Text("done").Build();

        await new LoopAgentRunner().RunAsync("t", workspace, backend, ["dotnet --version", "dotnet --list-sdks"], CancellationToken.None);

        string Result(int request) => backend.Requests[request].Messages[^1].Parts.OfType<ToolResultPart>().Single().Content;
        Assert.True(ProofRan(Result(1)), Result(1));
        Assert.True(ProofRan(Result(2)), Result(2));
        Assert.StartsWith("error: command not permitted", Result(3), StringComparison.Ordinal);
    }
}
