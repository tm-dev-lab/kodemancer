using System.Diagnostics;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Windows;
using Xunit.Abstractions;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>
/// Real processes in a Job Object. Windows only (runs in CI on windows-latest); returns early with
/// a note elsewhere. Uses only cmd.exe, ping.exe, sort.exe and Windows PowerShell (memory test), with generous timeouts.
/// </summary>
public sealed class WindowsCommandRunnerTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

    private bool Skip()
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }
        output.WriteLine("skipped: the Job Object runner is Windows-only");
        return true;
    }

    private static Task<CommandResult> Run(CommandSpec spec, CancellationToken ct = default) =>
        new WindowsCommandRunner().RunAsync(spec, ct);

    private static CommandSpec PowerShell(CommandFixture f, string script) =>
        f.Spec(f.Which("powershell"), "-NoProfile", "-NonInteractive", "-NoLogo", "-Command", script);

    [Fact]
    public async Task Run_ExitCodeAndBothStreams_AreReported_LTP061()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Run(f.Spec(f.Which("cmd"), "/c", "echo out& echo err 1>&2& exit /b 3"));
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(3, r.ExitCode);
        Assert.Equal("out", r.Stdout.Trim());
        Assert.Equal("err", r.Stderr.Trim());
    }

    [Fact]
    public async Task Run_StdinIsNul_SortReturnsAtOnce_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Run(f.Spec(f.Which("sort")) with { Timeout = TimeSpan.FromSeconds(60) });
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(0, r.ExitCode);
        Assert.True(r.Duration < Slack, $"sort took {r.Duration}");
    }

    [Fact]
    public async Task Run_EnvironmentDropsSecretNames_M116_LTP062()
    {
        if (Skip())
        {
            return;
        }
        const string name = "KM_TEST_PARENT_TOKEN"; // M1-16: a secret-looking name is never inherited
        Environment.SetEnvironmentVariable(name, "leaked");
        try
        {
            using var f = new CommandFixture();
            var r = await Run(f.Spec(f.Which("cmd"), "/c", $"echo [%{name}%][%KM_CHILD%][%NO_COLOR%]"));
            Assert.DoesNotContain("leaked", r.Stdout, StringComparison.Ordinal);
            Assert.Contains("[child][1]", r.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Run_BatchFile_RunsThroughCmd_LTP053()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var bat = Path.Combine(f.Dir, "hello.cmd");
        await File.WriteAllTextAsync(bat, "@echo hello %~1\r\n");
        var r = await Run(f.Spec(bat, "big world") with { IsBatchFile = true });
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal("hello big world", r.Stdout.Trim());
    }

    /// <summary>
    /// A batch file starts a grandchild loop that appends to tick.txt every second, then waits.
    /// cmd.exe only (no PowerShell: its cold start and module autoload on CI can eat the whole
    /// timeout before anything is printed). After the timeout kill, the file must stop growing.
    /// </summary>
    [Fact]
    public async Task Run_Timeout_JobKillsTheWholeTree_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        await File.WriteAllTextAsync(Path.Combine(f.Dir, "grand.cmd"),
            "@echo off\r\n:loop\r\necho x>>tick.txt\r\nping -n 2 127.0.0.1 >nul\r\ngoto loop\r\n");
        var tree = Path.Combine(f.Dir, "tree.cmd");
        await File.WriteAllTextAsync(tree, "@echo off\r\nstart \"\" /b cmd /d /c grand.cmd\r\necho started\r\nping -n 300 127.0.0.1 >nul\r\n");
        var clock = Stopwatch.StartNew();
        var r = await Run(f.Spec(tree) with { IsBatchFile = true, Timeout = TimeSpan.FromSeconds(8) });
        Assert.True(r.Termination == CommandTermination.TimedOut, CommandFixture.Describe(r));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8) + Slack, $"took {clock.Elapsed}");
        Assert.Contains("started", r.Stdout, StringComparison.Ordinal);
        var tick = Path.Combine(f.Dir, "tick.txt");
        Assert.True(File.Exists(tick) && new FileInfo(tick).Length > 0, "the grandchild never ran; " + CommandFixture.Describe(r));
        var before = new FileInfo(tick).Length;
        await Task.Delay(TimeSpan.FromSeconds(4));
        Assert.True(new FileInfo(tick).Length == before, "the grandchild kept writing after the job kill");
    }

    [Fact]
    public async Task Run_Cancelled_JobKillsTheTree_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var r = await Run(f.Spec(f.Which("ping"), "-n", "300", "127.0.0.1"), cts.Token);
        Assert.Equal(CommandTermination.Cancelled, r.Termination);
        Assert.True(r.Duration < Slack, $"took {r.Duration}");
    }

    /// <summary>A batch file starts 40 background pings under a cap of 6 processes (cmd.exe only, so it trips within seconds).</summary>
    [Fact]
    public async Task Run_TooManyProcesses_TripsTheProcessLimitAndSaysSo_LTP063_LTP064()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var bomb = Path.Combine(f.Dir, "spawn.cmd");
        await File.WriteAllTextAsync(bomb,
            "@echo off\r\nfor /l %%i in (1,1,40) do start \"\" /b ping -n 120 127.0.0.1 >nul\r\nping -n 120 127.0.0.1 >nul\r\n");
        var spec = f.Spec(bomb) with
        {
            IsBatchFile = true,
            Timeout = TimeSpan.FromSeconds(120),
            Limits = new ResourceLimits(2048 * ResourceLimits.MiB, 6),
        };
        var r = await Run(spec);
        Assert.True(r.Termination == CommandTermination.ProcessLimit, CommandFixture.Describe(r));
        Assert.Equal(LimitEvidence.JobNotification, r.LimitEvidence);
        Assert.True(r.Duration < TimeSpan.FromSeconds(60), $"took {r.Duration}");
        var text = CommandOutputFormatter.Format(r);
        Assert.StartsWith("exit: killed (process limit)", text, StringComparison.Ordinal);
        Assert.Contains("process limit (6 processes)", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Allocates 64 MiB arrays under a 512 MiB job cap. Only language constructs and .NET calls, no
    /// cmdlets, so PowerShell never autoloads a module (that scan dominated the first CI timings).
    /// M3-40: the script prints where it got to, so a failure says whether PowerShell never reached the script (a stalled
    /// start) or allocated past the cap (a real bug). One CI time-out printed nothing, so it could not tell them apart.
    /// </summary>
    [Fact]
    public async Task Run_TooMuchMemory_TripsTheMemoryLimitAndSaysSo_LTP063_LTP064()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        const string script = "[Console]::Out.WriteLine('stage: script started'); [Console]::Out.Flush(); "
            + "$c = [System.Collections.ArrayList]::new(); "
            + "for ($i = 0; $i -lt 64; $i++) { [void]$c.Add([byte[]]::new(64MB)) }; "
            + "[Console]::Out.WriteLine('stage: allocated ' + $c.Count + ' x 64 MiB'); [Console]::Out.Flush(); "
            + "[System.Threading.Thread]::Sleep(120000)";
        var spec = PowerShell(f, script) with { Timeout = TimeSpan.FromSeconds(120), Limits = new ResourceLimits(512 * ResourceLimits.MiB, 64) };
        var r = await Run(spec);
        Assert.True(r.Termination == CommandTermination.MemoryLimit, CommandFixture.Describe(r));
        Assert.Equal(LimitEvidence.JobNotification, r.LimitEvidence);
        Assert.True(r.Duration < TimeSpan.FromSeconds(100), $"took {r.Duration}");
        Assert.Contains("memory limit (512 MiB)", CommandOutputFormatter.Format(r), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_MissingProgram_IsStartFailure()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Run(f.Spec(Path.Combine(f.Dir, "missing.exe")));
        Assert.Equal(CommandTermination.StartFailed, r.Termination);
        Assert.NotNull(r.StartError);
    }
}
