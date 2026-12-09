using System.Diagnostics;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Evals;

public sealed class CheckEvaluatorTests : IDisposable
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(4);

    private readonly string _root = Directory.CreateTempSubdirectory("check-evaluator-tests-").FullName;
    private readonly string _runs;
    private readonly string _pidFile;

    public CheckEvaluatorTests()
    {
        _runs = Path.Combine(_root, "runs");
        Directory.CreateDirectory(_runs);
        _pidFile = Path.Combine(_root, "pids.txt");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// A command that starts a long-lived child and writes its own pid and the child's pid to
    /// <see cref="_pidFile"/>, then waits on the child.
    /// </summary>
    private EvalCheck.CommandExitsZero TreeCommand() => OperatingSystem.IsWindows()
        ? new EvalCheck.CommandExitsZero("powershell", [
            "-NoProfile", "-NonInteractive", "-Command",
            "$c = Start-Process -FilePath ping -ArgumentList '-n','120','127.0.0.1' -PassThru -NoNewWindow; " +
            $"Set-Content -LiteralPath '{_pidFile}' -Value @($PID, $c.Id); Wait-Process -Id $c.Id"])
        : new EvalCheck.CommandExitsZero("sh", ["-c", $"sleep 120 & echo $$ $! > '{_pidFile}'; wait"]);

    private int[] ReadPids()
    {
        Assert.True(File.Exists(_pidFile), "command did not record its pids");
        return File.ReadAllText(_pidFile)
            .Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
    }

    private async Task WaitForPidsAsync()
    {
        for (var i = 0; i < 300 && (!File.Exists(_pidFile) || ReadPids().Length < 2); i++)
        {
            await Task.Delay(100);
        }
    }

    private static bool IsAlive(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            // An orphan may linger as a zombie until its reaper runs; a zombie is dead.
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var state = stat[stat.LastIndexOf(')') + 2];
                return state is not 'Z' and not 'X';
            }
            catch (IOException)
            {
                return false;
            }
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task AssertAllDeadAsync(int[] pids)
    {
        Assert.Equal(2, pids.Length);
        for (var i = 0; i < 100 && pids.Any(IsAlive); i++)
        {
            await Task.Delay(100);
        }
        Assert.All(pids, pid => Assert.False(IsAlive(pid), $"process {pid} still running"));
    }

    private static EvalScenario CommandScenario(EvalCheck check) => new()
    {
        Id = "cmd",
        Prompt = "p",
        SeedFiles = new Dictionary<string, string> { ["README.md"] = "seed" },
        Script = FakeScript.Create().Text("done"),
        Checks = [check],
    };

    [Fact]
    public async Task RunAsync_CommandTimesOut_ReturnsTimedOutKillsTreeAndDeletesWorkspace()
    {
        var runner = new EvalRunner(new ScriptedWriteRunner(), _runs, ShortTimeout);

        var result = await runner.RunAsync(CommandScenario(TreeCommand()), CancellationToken.None);

        Assert.Equal(EvalStatus.Failed, result.Status);
        Assert.Equal("timed out", Assert.Single(result.Checks).Detail);
        Assert.Null(result.CleanupError);
        await AssertAllDeadAsync(ReadPids());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_runs));
    }

    [Fact]
    public async Task RunAsync_CallerCancelsDuringCommand_SurfacesCancellationKillsTreeAndDeletesWorkspace()
    {
        var runner = new EvalRunner(new ScriptedWriteRunner(), _runs);
        using var cts = new CancellationTokenSource();

        var run = runner.RunAsync(CommandScenario(TreeCommand()), cts.Token);
        await WaitForPidsAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await AssertAllDeadAsync(ReadPids());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_runs));
    }

    [Fact]
    public async Task EvaluateAsync_CommandTimesOut_ReturnsFailedResult()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws")).FullName;

        var result = await CheckEvaluator.EvaluateAsync(TreeCommand(), workspace, CancellationToken.None, ShortTimeout);

        Assert.False(result.Passed);
        Assert.Equal("timed out", result.Detail);
        await AssertAllDeadAsync(ReadPids());
    }

    [Fact]
    public async Task EvaluateAsync_InvalidPattern_ReturnsFailedCheck()
    {
        var result = await CheckEvaluator.EvaluateAsync(new EvalCheck.TestCount("*.txt", "(", 1), _root, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.StartsWith("invalid pattern", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EvaluateAsync_RegexTimeout_ReturnsFailedCheck()
    {
        File.WriteAllText(Path.Combine(_root, "slow.txt"), new string('a', 5000) + "!");

        var result = await CheckEvaluator.EvaluateAsync(
            new EvalCheck.TestCount("slow.txt", "^(a|aa)+$", 1), _root, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Equal("pattern timed out", result.Detail);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task EvaluateAsync_TestCountMax_FailsAboveBound(int matches, bool expected)
    {
        File.WriteAllText(Path.Combine(_root, "a.py"), string.Concat(Enumerable.Repeat("x = 1.2\n", matches)));

        var result = await CheckEvaluator.EvaluateAsync(
            new EvalCheck.TestCount("a.py", @"1\.2", 1, 2), _root, CancellationToken.None);

        Assert.Equal(expected, result.Passed);
    }
}
