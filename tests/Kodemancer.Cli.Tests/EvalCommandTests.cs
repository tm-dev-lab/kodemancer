using System.Text.Json;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary><c>eval</c> end to end with the configured backend replaced by the fake provider.</summary>
public class EvalCommandTests
{
    private static FakeToolCall Call(string name, object args) => new(null, name, JsonSerializer.Serialize(args));

    /// <summary>The scenario's own script writes "scripted"; its check wants "from-model".</summary>
    private const string WriteScenario =
        """
        {
          "id": "001-write",
          "requires": ["agent-loop"],
          "prompt": "Create a.txt",
          "turns": [
            { "toolCalls": [ { "name": "write_file", "arguments": { "path": "a.txt", "content": "scripted" } } ] },
            { "text": "done" }
          ],
          "checks": [ { "kind": "file_contains", "path": "a.txt", "text": "from-model" } ]
        }
        """;

    /// <summary>Declares the tool "lang" as data; the harness knows no tool by name.</summary>
    private const string ToolScenario =
        """
        {
          "id": "002-tool",
          "requires": ["agent-loop"],
          "tools": [ { "id": "lang", "expect": "^Lang 3\\.", "probes": [
            { "run": ["lang3"], "check": ["--version"] },
            { "run": ["lng", "-3"], "check": ["--version"], "os": "windows" } ] } ],
          "proof": ["{tool:lang} -m test"],
          "prompt": "Run the tests",
          "turns": [ { "text": "done" } ],
          "checks": [ { "kind": "command_exits_zero", "command": "{tool:lang}", "args": ["-m", "unittest"] } ]
        }
        """;

    private static ToolResolver NoTools() => new((_, _) => null, "linux");
    private static CliSandbox Box(params (string Name, string Json)[] scenarios)
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.Env["KM_TEST_ANTHROPIC"] = CliSandbox.FakeKey;
        var dir = Directory.CreateDirectory(Path.Combine(box.Root, "scenarios")).FullName;
        foreach (var (name, json) in scenarios)
        {
            File.WriteAllText(Path.Combine(dir, name), json);
        }
        return box;
    }

    private static string[] Eval(CliSandbox box, params string[] extra) => ["eval", "--scenarios-dir", Path.Combine(box.Root, "scenarios"), .. extra];

    private static FakeModelBackend Writes(string content) => new([
        ScriptedTurn.FromToolCalls([Call("write_file", new { path = "a.txt", content })]),
        ScriptedTurn.FromText("done"),
    ]);

    [Fact]
    public async Task Eval_ConfiguredBackendReplacesTheScript_ChecksDecide()
    {
        using var box = Box(("001.json", WriteScenario));
        var model = Writes("from-model");

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => model), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        var stdout = box.Out.ToString();
        Assert.Contains("PASS 001-write", stdout, StringComparison.Ordinal);
        Assert.Contains("1 passed, 0 failed, 0 skipped", stdout, StringComparison.Ordinal);
        Assert.Equal("claude-sonnet-4-5", model.Requests[0].Model);
        Assert.Contains("loop extras: all on", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_LoopOff_SummaryNamesTheExtrasOff_M1_17()
    {
        using var box = Box(("001.json", WriteScenario));
        var model = Writes("from-model");

        var code = await CliApp.RunAsync(Eval(box, "--loop-off", "final-check", "--loop-off", "alternation"), box.Host(backend: () => model), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Contains("loop extras off: alternation, final-check", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_CommandsNeverSeeTheProviderKeyVariable_EvenWithoutASecretWord_M116()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // printenv is the probe here; the scrub itself is OS-independent (CommandEnvironment.Build)
        }
        // The keyRef names a variable whose name looks harmless; only the exact-name scrub keeps it from commands.
        var keyVar = "KM_ROUTER_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var control = "KM_PLAIN_" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        const string Scenario =
            """
            {
              "id": "003-env",
              "requires": ["agent-loop"],
              "proof": ["printenv"],
              "prompt": "Show the environment",
              "turns": [ { "text": "done" } ],
              "checks": [ { "kind": "file_contains", "path": "a.txt", "text": "x" } ]
            }
            """;
        using var box = Box(("003.json", Scenario));
        box.WriteConfig(CliSandbox.AnthropicConfig.Replace("env:KM_TEST_ANTHROPIC", "env:" + keyVar, StringComparison.Ordinal));
        box.Env[keyVar] = CliSandbox.FakeKey;
        var model = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "printenv" })]),
            ScriptedTurn.FromText("done"),
        ]);
        Environment.SetEnvironmentVariable(keyVar, CliSandbox.FakeKey);
        Environment.SetEnvironmentVariable(control, "visible");
        try
        {
            await CliApp.RunAsync(Eval(box), box.Host(backend: () => model), CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyVar, null);
            Environment.SetEnvironmentVariable(control, null);
        }

        var result = model.Requests[1].Messages[^1].Parts.OfType<Kodemancer.Core.Models.ToolResultPart>().Single();
        Assert.False(result.IsError, result.Content);
        Assert.Contains(control + "=visible", result.Content, StringComparison.Ordinal);
        Assert.DoesNotContain(keyVar + "=", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_FailingCheck_ExitsNine()
    {
        using var box = Box(("001.json", WriteScenario));

        // The model does what the scenario script does ("scripted"), and the check rejects it: the script is not used.
        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => Writes("scripted")), CancellationToken.None);

        Assert.Equal(ExitCodes.EvalFailed, code);
        Assert.Contains("FAIL 001-write", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("check file_contains a.txt", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("0 passed, 1 failed, 0 skipped", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_MissingScenarioDir_ExitsTwo()
    {
        using var box = Box();

        var code = await CliApp.RunAsync(["eval", "--scenarios-dir", Path.Combine(box.Root, "nope")], box.Host(backend: () => Writes("x")), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("cannot find evals/scenarios", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_AllSkippedForMissingTool_ExitsNineAndNamesToolScenariosAndProbes()
    {
        using var box = Box(("002.json", ToolScenario));

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => Writes("x"), tools: NoTools()), CancellationToken.None);

        Assert.Equal(ExitCodes.EvalFailed, code);
        Assert.Contains("SKIP 002-tool (missing tool lang; tried lang3 --version)", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("0 passed, 0 failed, 1 skipped", box.Out.ToString(), StringComparison.Ordinal);
        var err = box.Err.ToString();
        Assert.Contains("tool lang: not found (tried lang3 --version)", err, StringComparison.Ordinal);
        Assert.Contains("missing tool lang: skipped 002-tool; tried lang3 --version", err, StringComparison.Ordinal);
        Assert.Contains("no scenario was evaluated: 1 skipped for missing capabilities: tool lang", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_SomePassedSomeSkipped_ExitsZeroAndCountsTheSkips()
    {
        using var box = Box(("001.json", WriteScenario), ("002.json", ToolScenario));

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => Writes("from-model"), tools: NoTools()), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Contains("1 passed, 0 failed, 1 skipped", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_ResolvedTool_IsUsedByTheChecks()
    {
        using var box = Box(("002.json", ToolScenario.Replace("\"lang3\"", "\"dotnet\", \"--no-such-flag-km\"", StringComparison.Ordinal)));
        // The probe answers for "dotnet"; the check then runs `dotnet --no-such-flag-km -m unittest`, which fails.
        var resolver = new ToolResolver((exe, args) => exe == "dotnet" ? (0, "Lang 3.9") : null, "linux");

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => new FakeModelBackend([ScriptedTurn.FromText("done")]), tools: resolver), CancellationToken.None);

        Assert.Equal(ExitCodes.EvalFailed, code);
        Assert.Contains("check command_exits_zero dotnet --no-such-flag-km -m unittest", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("tool lang: `dotnet --no-such-flag-km`", box.Err.ToString(), StringComparison.Ordinal);
    }
}
