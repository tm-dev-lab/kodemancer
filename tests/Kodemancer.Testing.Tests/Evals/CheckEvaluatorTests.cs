using System.Diagnostics;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Testing.Tests.Evals;

/// <summary>
/// M3-40: the command limit runs on a <see cref="ManualTimeProvider"/>, moved only once the command has recorded its
/// pids, so a slow start (Windows PowerShell on a loaded 2-core runner took up to 36 s) can never let the limit fire
/// first. "Eventually" conditions wait on real signals with generous bounds that fail loudly.
/// </summary>
public sealed class CheckEvaluatorTests : IDisposable
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(4);

    /// <summary>How long a command may take to start and record its pids before the test gives up.</summary>
    private static readonly TimeSpan StartBound = TimeSpan.FromMinutes(2);

    private readonly string _root = Directory.CreateTempSubdirectory("check-evaluator-tests-").FullName;
    private readonly string _runs;
    private readonly string _pidFile;
    private readonly ManualTimeProvider _clock = new();

    public CheckEvaluatorTests()
    {
        _runs = Path.Combine(_root, "runs");
        Directory.CreateDirectory(_runs);
        _pidFile = Path.Combine(_root, "pids.txt");
    }

    // Windows can hold a just-killed tree's files for a moment: retried briefly (M3-30).
    public void Dispose() => TempTree.Delete(_root);

    /// <summary>
    /// A command that starts a long-lived child and records its own pid and the child's pid in <see cref="_pidFile"/>
    /// (written aside, then moved, so a reader never sees half of it), then waits on the child. The Windows script uses
    /// .NET calls only: a cmdlet makes Windows PowerShell autoload its module, which dominated the start-up on CI.
    /// </summary>
    private EvalCheck.CommandExitsZero TreeCommand()
    {
        var partial = _pidFile + ".partial";
        return OperatingSystem.IsWindows()
            ? new EvalCheck.CommandExitsZero("powershell", [
                "-NoProfile", "-NonInteractive", "-NoLogo", "-Command",
                "$i = [System.Diagnostics.ProcessStartInfo]::new('ping', '-n 120 127.0.0.1'); $i.UseShellExecute = $false; " +
                "$c = [System.Diagnostics.Process]::Start($i); " +
                $"[System.IO.File]::WriteAllText('{partial}', [string]$PID + ' ' + [string]$c.Id); " +
                $"[System.IO.File]::Move('{partial}', '{_pidFile}'); $c.WaitForExit()"])
            : new EvalCheck.CommandExitsZero("sh", ["-c", $"sleep 120 & echo $$ $! > '{partial}' && mv '{partial}' '{_pidFile}'; wait"]);
    }

    private int[] ReadPids()
    {
        Assert.True(File.Exists(_pidFile), "command did not record its pids");
        return File.ReadAllText(_pidFile)
            .Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
    }

    /// <summary>
    /// Waits until the command has recorded both pids and the command limit's timer is armed. Fails loudly if the run
    /// ends first or the command does not get there within <see cref="StartBound"/>.
    /// </summary>
    private async Task<int[]> WaitUntilRunningAsync(Task run)
    {
        var clock = Stopwatch.StartNew();
        while (!(File.Exists(_pidFile) && _clock.ActiveTimers > 0))
        {
            Assert.False(run.IsCompleted, $"the run ended before the command recorded its pids: {run.Status}");
            Assert.True(clock.Elapsed < StartBound,
                $"the command did not record its pids within {StartBound} (pid file: {File.Exists(_pidFile)}, armed timers: {_clock.ActiveTimers})");
            await Task.Delay(50);
        }
        return ReadPids();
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
        // A killed process can take a moment to be gone on a loaded runner; bounded, then the assertion says which.
        var clock = Stopwatch.StartNew();
        while (pids.Any(IsAlive) && clock.Elapsed < TimeSpan.FromSeconds(30))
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
        var runner = new EvalRunner(new ScriptedWriteRunner(), _runs, ShortTimeout, _clock);

        var run = runner.RunAsync(CommandScenario(TreeCommand()), CancellationToken.None);
        var pids = await WaitUntilRunningAsync(run);
        _clock.Advance(ShortTimeout);
        var result = await run.WaitAsync(StartBound);

        Assert.Equal(EvalStatus.Failed, result.Status);
        Assert.Equal("timed out", Assert.Single(result.Checks).Detail);
        Assert.Null(result.CleanupError);
        await AssertAllDeadAsync(pids);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_runs));
    }

    [Fact]
    public async Task RunAsync_CallerCancelsDuringCommand_SurfacesCancellationKillsTreeAndDeletesWorkspace()
    {
        // The manual clock never moves here: the default two-minute limit cannot fire, only the caller's cancellation.
        var runner = new EvalRunner(new ScriptedWriteRunner(), _runs, commandClock: _clock);
        using var cts = new CancellationTokenSource();

        var run = runner.RunAsync(CommandScenario(TreeCommand()), cts.Token);
        var pids = await WaitUntilRunningAsync(run);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(StartBound));
        await AssertAllDeadAsync(pids);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_runs));
    }

    [Fact]
    public async Task EvaluateAsync_CommandTimesOut_ReturnsFailedResult()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws")).FullName;

        var evaluation = CheckEvaluator.EvaluateAsync(TreeCommand(), workspace, CancellationToken.None, ShortTimeout, _clock);
        var pids = await WaitUntilRunningAsync(evaluation);
        _clock.Advance(ShortTimeout);
        var result = await evaluation.WaitAsync(StartBound);

        Assert.False(result.Passed);
        Assert.Equal("timed out", result.Detail);
        await AssertAllDeadAsync(pids);
    }

    /// <summary>M3-40: the limit is measured on the clock given, so a command that is still running is not timed out early.</summary>
    [Fact]
    public async Task EvaluateAsync_ClockShortOfTheLimit_CommandKeepsRunning()
    {
        var workspace = Directory.CreateDirectory(Path.Combine(_root, "ws")).FullName;

        var evaluation = CheckEvaluator.EvaluateAsync(TreeCommand(), workspace, CancellationToken.None, ShortTimeout, _clock);
        var pids = await WaitUntilRunningAsync(evaluation);
        _clock.Advance(ShortTimeout - TimeSpan.FromMilliseconds(1));
        await Task.Delay(200);

        Assert.False(evaluation.IsCompleted);
        Assert.All(pids, pid => Assert.True(IsAlive(pid), $"process {pid} ended before the limit"));
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("timed out", (await evaluation.WaitAsync(StartBound)).Detail);
        await AssertAllDeadAsync(pids);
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
