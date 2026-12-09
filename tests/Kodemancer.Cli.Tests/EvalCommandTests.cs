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

    private const string PythonScenario =
        """
        {
          "id": "002-python",
          "requires": ["agent-loop", "python3"],
          "prompt": "Run the tests",
          "turns": [ { "text": "done" } ],
          "checks": [ { "kind": "command_exits_zero", "command": "{python}", "args": ["-m", "unittest"] } ]
        }
        """;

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
    public async Task Eval_AllSkippedForMissingPython_ExitsNineAndNamesTheCapability()
    {
        using var box = Box(("002.json", PythonScenario));

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => Writes("x"), python: () => null), CancellationToken.None);

        Assert.Equal(ExitCodes.EvalFailed, code);
        Assert.Contains("SKIP 002-python", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("0 passed, 0 failed, 1 skipped", box.Out.ToString(), StringComparison.Ordinal);
        var err = box.Err.ToString();
        Assert.Contains("no scenario was evaluated", err, StringComparison.Ordinal);
        Assert.Contains("python3 (no Python 3 launcher found; tried python3, python)", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_SomePassedSomeSkipped_ExitsZeroAndCountsTheSkips()
    {
        using var box = Box(("001.json", WriteScenario), ("002.json", PythonScenario));

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => Writes("from-model"), python: () => null), CancellationToken.None);

        Assert.Equal(ExitCodes.Done, code);
        Assert.Contains("1 passed, 0 failed, 1 skipped", box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Eval_ResolvedLauncher_IsUsedByTheChecks()
    {
        using var box = Box(("002.json", PythonScenario));
        // A stand-in "launcher" whose `-m unittest` fails: proves the check runs the resolved program, not python3.
        var launcher = new PythonLauncher("dotnet", ["--no-such-flag-km"], "3.99");

        var code = await CliApp.RunAsync(Eval(box), box.Host(backend: () => new FakeModelBackend([ScriptedTurn.FromText("done")]), python: () => launcher), CancellationToken.None);

        Assert.Equal(ExitCodes.EvalFailed, code);
        Assert.Contains("check command_exits_zero dotnet --no-such-flag-km -m unittest", box.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("python: `dotnet --no-such-flag-km` (Python 3.99)", box.Err.ToString(), StringComparison.Ordinal);
    }
}
