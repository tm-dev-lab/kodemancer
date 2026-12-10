using System.Collections.Concurrent;
using System.Diagnostics;
using Kodemancer.Core.Tools.Commands;
using Xunit.Abstractions;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>Real processes through the POSIX runner. Skipped (early return with a note) on Windows.</summary>
public sealed class PosixCommandRunnerTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(10);

    private bool Skip()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        output.WriteLine("skipped: POSIX runner");
        return true;
    }

    private static Task<CommandResult> Sh(CommandFixture f, string script, double timeoutSeconds = 60, CancellationToken ct = default) =>
        new PosixCommandRunner().RunAsync(f.Spec("/bin/sh", "-c", script) with { Timeout = TimeSpan.FromSeconds(timeoutSeconds) }, ct);

    [Fact]
    public async Task Run_ExitCodeAndBothStreams_AreReported_LTP061()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Sh(f, "echo out; echo err >&2; exit 3");
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(3, r.ExitCode);
        Assert.Equal("out\n", r.Stdout);
        Assert.Equal("err\n", r.Stderr);
    }

    [Fact]
    public async Task Run_StdinIsClosed_CatReturnsAtOnce_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await new PosixCommandRunner().RunAsync(f.Spec(f.Which("cat")) with { Timeout = TimeSpan.FromSeconds(30) }, CancellationToken.None);
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(0, r.ExitCode);
        Assert.True(r.Duration < Slack, $"cat took {r.Duration}");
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
            var r = await Sh(f, $"echo \"[${name}][$KM_CHILD][$GIT_CONFIG_NOSYSTEM]\"");
            Assert.Equal("[][child][1]\n", r.Stdout);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task Run_Timeout_KillsAndKeepsPartialOutput_LTP059()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var clock = Stopwatch.StartNew();
        var r = await Sh(f, "echo started; echo warming >&2; sleep 30", timeoutSeconds: 1.5);
        Assert.Equal(CommandTermination.TimedOut, r.Termination);
        Assert.True(clock.Elapsed < Slack, $"took {clock.Elapsed}");
        Assert.Equal("started\n", r.Stdout);
        Assert.Equal("warming\n", r.Stderr);
        var text = CommandOutputFormatter.Format(r);
        Assert.StartsWith("exit: timeout (1 s)\nstarted", text, StringComparison.Ordinal);
        Assert.EndsWith(CommandOutputFormatter.TimeoutGuidance, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Timeout_KillsTheWholeTree_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        // The child forks a grandchild sleeper, then a nested shell forks a great-grandchild.
        var r = await Sh(f, "sleep 60 & echo $!; sh -c 'sleep 60 & echo $!; wait' & wait", timeoutSeconds: 2);
        Assert.Equal(CommandTermination.TimedOut, r.Termination);
        var pids = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(CommandFixture.ParsePid).ToList();
        Assert.Equal(2, pids.Count);
        foreach (var pid in pids)
        {
            Assert.True(await CommandFixture.IsGoneAsync(pid, Slack), $"descendant {pid} survived the kill");
        }
    }

    [Fact]
    public async Task Run_MainExitsLeavingBackgroundChild_ChildIsKilledAndRunEnds_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var clock = Stopwatch.StartNew();
        // The background sleeper keeps the stdout pipe open; the run must not wait for it.
        var r = await Sh(f, "sleep 60 & echo $!");
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(0, r.ExitCode);
        Assert.True(clock.Elapsed < Slack, $"took {clock.Elapsed}");
        Assert.True(await CommandFixture.IsGoneAsync(CommandFixture.ParsePid(r.Stdout), Slack));
    }

    [Fact]
    public async Task Run_Cancelled_KillsTreeAndReportsCancelled_LTP062()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var clock = Stopwatch.StartNew();
        var r = await Sh(f, "sleep 60 & echo $!; wait", ct: cts.Token);
        Assert.Equal(CommandTermination.Cancelled, r.Termination);
        Assert.True(clock.Elapsed < Slack, $"took {clock.Elapsed}");
        Assert.True(await CommandFixture.IsGoneAsync(CommandFixture.ParsePid(r.Stdout), Slack));
    }

    [Fact]
    public async Task Run_LargeProducer_IsDrainedAndBounded_LTP061()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Sh(f, "head -c 20000000 /dev/zero | tr '\\000' a; echo; echo END");
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(20_000_000 + 5, r.StdoutBytes);
        Assert.True(r.Stdout.Length < HeadTailBuffer.DefaultCapacity + 100, $"kept {r.Stdout.Length} chars");
        Assert.StartsWith("aaaa", r.Stdout, StringComparison.Ordinal);
        Assert.Contains("bytes omitted", r.Stdout, StringComparison.Ordinal);
        Assert.EndsWith("a\nEND\n", r.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_MissingWorkingDirectory_IsStartFailure()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var spec = f.Spec("/bin/sh", "-c", "true") with { WorkingDirectory = Path.Combine(f.Dir, "missing") };
        var r = await new PosixCommandRunner().RunAsync(spec, CancellationToken.None);
        Assert.Equal(CommandTermination.StartFailed, r.Termination);
        Assert.NotNull(r.StartError);
    }

    [Fact]
    public async Task Run_Heartbeat_ReportsBytesAndLastCompleteLine_LTP065()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var beats = new ConcurrentQueue<CommandProgress>();
        var spec = f.Spec("/bin/sh", "-c", "echo first; sleep 1; printf partial; sleep 1") with
        {
            HeartbeatInterval = TimeSpan.FromMilliseconds(100),
            OnProgress = beats.Enqueue,
        };
        var r = await new PosixCommandRunner().RunAsync(spec, CancellationToken.None);
        Assert.Equal(CommandTermination.Exited, r.Termination);
        Assert.NotEmpty(beats);
        Assert.Contains(beats, b => b.LastLine == "first" && b.BytesCaptured >= 6);
        Assert.DoesNotContain(beats, b => b.LastLine is not null && b.LastLine.Contains("partial", StringComparison.Ordinal));
        Assert.All(beats, b => Assert.Equal(spec.Timeout, b.Limit));
    }

    [Fact]
    public async Task Run_NonZeroWithForkMarker_IsReportedAsProcessLimit_LTP064()
    {
        if (Skip())
        {
            return;
        }
        using var f = new CommandFixture();
        var r = await Sh(f, "echo 'sh: fork: retry: Resource temporarily unavailable' >&2; exit 2");
        Assert.Equal(CommandTermination.ProcessLimit, r.Termination);
        Assert.Equal(LimitEvidence.OutputMarkers, r.LimitEvidence);
        Assert.Equal(2, r.ExitCode);
        var ok = await Sh(f, "echo 'cannot allocate memory'; exit 0");
        Assert.Equal(CommandTermination.Exited, ok.Termination);
    }
}
