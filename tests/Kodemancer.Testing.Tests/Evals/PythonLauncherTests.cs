using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Evals;

/// <summary>The Python 3 launcher the eval harness uses: python3, python, then py -3 on Windows.</summary>
public sealed class PythonLauncherTests
{
    private static Func<string, IReadOnlyList<string>, (int, string)?> Machine(Dictionary<string, (int, string)?> answers) =>
        (exe, args) => answers.GetValueOrDefault(string.Join(' ', args.Prepend(exe)));

    [Fact]
    public void Detect_Python3Works_PicksItFirst()
    {
        var found = PythonLauncher.Detect(false, Machine(new() { ["python3 --version"] = (0, "Python 3.12.1\n"), ["python --version"] = (0, "Python 3.11.0") }));

        Assert.Equal("python3", found?.Display);
        Assert.Equal("3.12.1", found?.Version);
    }

    [Fact]
    public void Detect_WindowsStoreAliasAndPython2_AreRejectedAndPyDash3IsUsed()
    {
        var found = PythonLauncher.Detect(true, Machine(new()
        {
            ["python3 --version"] = (9009, ""), // Microsoft Store alias: non-zero, prints nothing
            ["python --version"] = (0, "Python 2.7.18"),
            ["py -3 --version"] = (0, "Python 3.13.0"),
        }));

        Assert.NotNull(found);
        Assert.Equal("py", found.Executable);
        Assert.Equal(["-3"], found.PrefixArgs);
        Assert.Equal("py -3", found.Display);
    }

    [Fact]
    public void Detect_StoreAliasThatExitsZeroWithoutOutput_IsRejected()
    {
        Assert.Null(PythonLauncher.Detect(false, Machine(new() { ["python3 --version"] = (0, ""), ["python --version"] = null })));
    }

    [Fact]
    public void Detect_PyLauncherOffWindows_IsNotProbed()
    {
        Assert.Null(PythonLauncher.Detect(false, Machine(new() { ["py -3 --version"] = (0, "Python 3.12.0") })));
        Assert.Equal("python3, python", PythonLauncher.CandidatesText(false));
        Assert.Equal("python3, python, py -3", PythonLauncher.CandidatesText(true));
    }

    [Theory]
    [InlineData("py -3 -m unittest discover -s tests -t .")]
    [InlineData("python3 -m unittest discover -s tests -t .")]
    public void Evaluate_PythonUnderAnAllowPattern_IsNeverAllow_LTP070(string command)
    {
        // Why the eval uses the project test command (LTP-074 a) instead of allowlist patterns for Python.
        var policy = new CommandPolicy(["py -3 -m unittest *", "python3 -m unittest *"]);

        Assert.NotEqual(Verdict.Allow, CommandEvaluator.Evaluate(CommandTokenizer.Tokenize(command).Value, policy, AgentRole.Developer, windows: true).Verdict);
    }

    [Theory]
    [InlineData("{python} -m unittest discover -s tests -t .", true)]
    [InlineData("{python}  -m unittest  discover -s tests -t .", true)]
    [InlineData("{python} -m unittest discover -s src", false)]
    [InlineData("{python} -m py_compile src/a.py", false)]
    [InlineData("{python} -c print(1)", false)]
    public async Task RunAsync_LauncherTestCommand_RunsWithoutAHumanAndNothingElseDoes_LTP074(string template, bool permitted)
    {
        if (PythonLauncher.Detected is not { } python)
        {
            return; // the program must resolve before the gate decides; no Python here
        }
        var command = template.Replace(PythonLauncher.Placeholder, python.Display, StringComparison.Ordinal);
        var workspace = Directory.CreateTempSubdirectory("launcher-gate-").FullName;
        var backend = FakeScript.Create().ToolCall("run_command", new { command }).Text("done").Build();

        await new LoopAgentRunner(python).RunAsync("t", workspace, backend, CancellationToken.None);

        var result = backend.Requests[1].Messages[^1].Parts.OfType<ToolResultPart>().Single();
        Assert.True(permitted == !result.Content.StartsWith("error: command not permitted", StringComparison.Ordinal), result.Content);
        Directory.Delete(workspace, recursive: true);
    }

    [Fact]
    public void LoopAgentRunner_WithoutLauncher_LacksThePythonCapabilityAndAllowsNothing()
    {
        var runner = new LoopAgentRunner(python: null);

        Assert.DoesNotContain(LoopAgentRunner.PythonCapability, runner.Capabilities);
        Assert.Null(runner.TestCommand);
        Assert.Equal(LoopAgentRunner.BaseSystemPrompt, runner.SystemPrompt);
    }

    [Fact]
    public void LoopAgentRunner_WithLauncher_NamesItInThePrompt()
    {
        var runner = new LoopAgentRunner(new PythonLauncher("python", [], "3.12.0"));

        Assert.Contains(LoopAgentRunner.PythonCapability, runner.Capabilities);
        Assert.Equal("python -m unittest discover -s tests -t .", runner.TestCommand);
        Assert.Contains("Run the tests with exactly `python -m unittest discover -s tests -t .`", runner.SystemPrompt, StringComparison.Ordinal);
    }
}
