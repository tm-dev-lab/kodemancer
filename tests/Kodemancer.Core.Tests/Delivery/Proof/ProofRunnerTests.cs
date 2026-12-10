using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Proof;

/// <summary>Runner logic over a scripted <see cref="ICommandRunner"/>; programs resolve in a fake bin folder.</summary>
public sealed class ProofRunnerTests : IDisposable
{
    private static readonly ResourceLimits Limits = new(512 * ResourceLimits.MiB, 64);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "km-proof-test-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedRunner _runner = new();

    public ProofRunnerTests()
    {
        Directory.CreateDirectory(Worktree);
        Directory.CreateDirectory(Bin);
        File.WriteAllText(Path.Combine(Bin, OperatingSystem.IsWindows() ? "tool.exe" : "tool"), "x");
    }

    private string Worktree => Path.Combine(_dir, "wt");

    private string Bin => Path.Combine(_dir, "bin");

    [Fact]
    public async Task Run_AllPass_RecordsEachEntryBoundToShaAndHash_DLV031()
    {
        _runner.Enqueue(Exit(0, "ok 1"), Exit(0, "ok 2"));

        var e = await Run(["tool a", "tool b"]);

        Assert.Equal(ProofStatus.Passed, e.Status);
        Assert.Equal("sha1", e.TestedSha);
        Assert.Equal(ProofRunner.HashProof(["tool a", "tool b"]), e.ProofHash);
        Assert.Equal(["tool a", "tool b"], e.Runs.Select(r => r.Run.Command));
        Assert.Equal(["a"], _runner.Specs[0].Arguments);
        Assert.Equal(Worktree, _runner.Specs[0].WorkingDirectory);
        Assert.Equal(TimeSpan.FromSeconds(600), _runner.Specs[0].Timeout);
        Assert.Empty(e.Warnings);
        Assert.False(e.RerunUsed);
    }

    [Fact]
    public async Task Run_WorktreeThroughSymlink_ArgumentsStayInside_LTP040()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating a link may need a privilege there; the 8.3 temp path is the Windows analogue (CI).
        }
        var link = Path.Combine(_dir, "link");
        Directory.CreateSymbolicLink(link, Worktree);
        _runner.Enqueue(Exit(0, "ok"));

        var r = await new ProofRunner(_runner, Options()).RunAsync(["tool a"], link, "sha1", true, CancellationToken.None);

        Assert.Equal(ProofStatus.Passed, r.Value.Status);
        Assert.Equal(Worktree, _runner.Specs[0].WorkingDirectory);
    }

    [Fact]
    public async Task Run_BatchProgramOnWindows_SpawnsThroughBatchPath_LTP053()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        File.WriteAllText(Path.Combine(Bin, "npmish.cmd"), "x");
        _runner.Enqueue(Exit(0, "ok"));

        await new ProofRunner(_runner, Options() with
        {
            HostEnvironment = new Dictionary<string, string> { ["PATH"] = Bin, ["PATHEXT"] = ".EXE;.CMD" },
        }).RunAsync(["npmish test"], Worktree, "sha1", true, CancellationToken.None);

        Assert.True(_runner.Specs[0].IsBatchFile);
    }

    [Fact]
    public void HashProof_FramesEntries_DLV031() =>
        Assert.NotEqual(ProofRunner.HashProof(["a b", "c"]), ProofRunner.HashProof(["a", "b c"]));

    [Fact]
    public async Task Run_SecondEntryFails_StopsWithSignature_DLV034()
    {
        _runner.Enqueue(Exit(0, "ok"), Exit(3, "boom took 1.5s"));

        var e = await Run(["tool a", "tool b", "tool c"], rerun: false);

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.Equal(2, e.Runs.Count);
        Assert.Equal(1, e.Failure!.EntryIndex);
        Assert.Equal(3, e.Failure.ExitCode);
        Assert.Equal(["boom took <duration>"], e.Failure.Lines);
    }

    [Fact]
    public async Task Run_ShellOperator_RefusedWithoutRunning()
    {
        var e = await Run(["tool a && tool b"]);

        Assert.Equal(ProofStatus.Refused, e.Status);
        Assert.Equal(ProofCodes.ShellOperator, e.Problem!.Code);
        Assert.Empty(_runner.Specs);
    }

    [Fact]
    public async Task Run_RelativeProgramPath_RefusedAsInvalidEntry()
    {
        var e = await Run(["./tool"]);

        Assert.Equal(ProofStatus.Refused, e.Status);
        Assert.Equal(ProofCodes.InvalidEntry, e.Problem!.Code);
    }

    [Fact]
    public async Task Run_ArgumentOutsideWorktree_Refused()
    {
        var e = await Run(["tool " + Path.Combine(_dir, "elsewhere")]);

        Assert.Equal(ProofCodes.OutsideWorkspace, e.Problem!.Code);
        Assert.Empty(_runner.Specs);
    }

    [Fact]
    public async Task Run_UnresolvableProgram_IsEnvironmentalMissingProgram_DLV039()
    {
        _runner.Enqueue(Exit(0, "ok"));

        var e = await Run(["tool", "km-nope test"]);

        Assert.Equal(ProofStatus.MissingProgram, e.Status);
        Assert.Equal(ProofCodes.MissingProgram, e.Problem!.Code);
        Assert.Equal(BlockClass.Environmental, e.Problem.Class);
        Assert.Contains("km-nope", e.Problem.Detail, StringComparison.Ordinal);
        Assert.Single(_runner.Specs);
    }

    [Fact]
    public async Task Run_SpawnFailure_IsMissingProgramAndNotRerun_DLV039()
    {
        _runner.Enqueue(r => CommandResult.StartFailure("exec format error", r));

        var e = await Run(["tool"]);

        Assert.Equal(ProofStatus.MissingProgram, e.Status);
        Assert.Contains("exec format error", e.Problem!.Detail, StringComparison.Ordinal);
        Assert.False(e.RerunUsed);
        Assert.Single(_runner.Specs);
    }

    [Fact]
    public async Task Run_Timeout_IsFailureNotRerun_DLV032()
    {
        _runner.Enqueue(r => Result(CommandTermination.TimedOut, null, "partial", r));

        var e = await Run(["tool"]);

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.True(e.Runs.Single().Run.TimedOut);
        Assert.True(e.Failure!.TimedOut);
        Assert.False(e.RerunUsed);
    }

    [Fact]
    public async Task Run_FailThenPassOnRerun_IsFlakyWithBothRuns_DLV037()
    {
        _runner.Enqueue(Exit(1, "random fail"), Exit(0, "ok"));

        var e = await Run(["tool"]);

        Assert.Equal(ProofStatus.PassedFlaky, e.Status);
        Assert.True(e.Passed);
        Assert.True(e.RerunUsed);
        Assert.Equal([false, true], e.Runs.Select(r => r.IsRerun));
        var w = Assert.Single(e.Warnings);
        Assert.Equal(ProofCodes.Flaky, w.Code);
        Assert.Contains("random fail", w.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_RerunAlsoFails_FailsOnceAndOnlyOneRerun_DLV037()
    {
        _runner.Enqueue(Exit(1, "a"), Exit(1, "a"));

        var e = await Run(["tool"]);

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.Equal(2, e.Runs.Count);
        Assert.True(e.RerunUsed);
    }

    [Fact]
    public async Task Run_RerunAlreadySpent_NoRerun_DLV037()
    {
        _runner.Enqueue(Exit(1, "a"));

        var e = await Run(["tool"], rerun: false);

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.Single(e.Runs);
        Assert.False(e.RerunUsed);
    }

    [Fact]
    public async Task Run_ExitZeroNoOutput_WarnsSilentPass_DLV040()
    {
        _runner.Enqueue(Exit(0, "  \n"));

        var e = await Run(["tool"]);

        Assert.Equal(ProofStatus.Passed, e.Status);
        Assert.True(e.Runs.Single().SilentPass);
        Assert.Equal(ProofCodes.SilentPass, Assert.Single(e.Warnings).Code);
    }

    [Fact]
    public async Task Run_OutputWithSecret_RedactedAndTailBounded_DLV048_DLV032()
    {
        var key = "sk-" + "test0123456789abcdef";
        _runner.Enqueue(Exit(1, new string('x', 100) + "\nkey " + key));

        var e = await Run(["tool"], rerun: false, tailBytes: 64);

        var tail = e.Runs.Single().Run.OutputTail;
        Assert.DoesNotContain(key, tail, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", tail, StringComparison.Ordinal);
        Assert.True(tail.Length <= 64);
    }

    [Fact]
    public async Task Run_Cancelled_IsCodedError()
    {
        _runner.Enqueue(r => Result(CommandTermination.Cancelled, null, "", r));

        var r = await new ProofRunner(_runner, Options()).RunAsync(["tool"], Worktree, "sha1", true, CancellationToken.None);

        Assert.False(r.IsSuccess);
        Assert.Equal(ProofCodes.Cancelled, r.Error.Code);
    }

    [Fact]
    public async Task Run_EmptyList_IsCodedError()
    {
        var r = await new ProofRunner(_runner, Options()).RunAsync([], Worktree, "sha1", true, CancellationToken.None);

        Assert.Equal(DeliveryCodes.EmptyProof, r.Error.Code);
    }

    [Fact]
    public async Task Run_SecretVariable_NotInheritedAndTempIsPerRun()
    {
        _runner.Enqueue(Exit(0, "ok"));

        await Run(["tool"]);

        var env = _runner.Specs[0].Environment;
        Assert.False(env.ContainsKey("MY_API_TOKEN"));
        Assert.Contains("km-proof-", env["TMPDIR"], StringComparison.Ordinal);
        Assert.False(Directory.Exists(env["TMPDIR"]));
    }

    [Fact]
    public async Task Evidence_RoundTripsThroughDeliveryJson()
    {
        _runner.Enqueue(Exit(2, "bad"));
        var e = await Run(["tool"], rerun: false);

        var back = DeliveryJson.Deserialize<ProofEvidence>(DeliveryJson.Serialize(e));

        Assert.True(back.IsSuccess, back.IsSuccess ? null : back.Error.ToString());
        Assert.Equal(ProofStatus.Failed, back.Value.Status);
        Assert.True(e.Failure!.SameAs(back.Value.Failure));
        Assert.Equal(e.Runs[0].Run, back.Value.Runs[0].Run);
    }

    [Fact]
    public async Task Run_Progress_StartAndFinishPerRunWithCodes_RefusedEntryOnlyFinishes_M303()
    {
        _runner.Enqueue(Exit(0, "ok"), Exit(1, "random fail"), Exit(0, "ok"));
        var seen = new List<ProofEntryProgress>();

        var r = await new ProofRunner(_runner, Options()).RunAsync(["tool a", "tool b", "tool c && tool d"], Worktree, "sha1", true, seen.Add,
            CancellationToken.None);

        Assert.Equal(ProofStatus.Refused, r.Value.Status);
        Assert.Equal(
        [
            new(0, false, null, null), new(0, false, "passed", 0),
            new(1, false, null, null), new(1, false, "failed", 1), new(1, true, null, null), new(1, true, "passed", 0),
            new ProofEntryProgress(2, false, ProofCodes.ShellOperator, null), // refused before it ran: no start
        ], seen);
    }

    private async Task<ProofEvidence> Run(IReadOnlyList<string> proof, bool rerun = true, int tailBytes = 64 * 1024)
    {
        var r = await new ProofRunner(_runner, Options() with { TailBytes = tailBytes })
            .RunAsync(proof, Worktree, "sha1", rerun, CancellationToken.None);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error.ToString());
        return r.Value;
    }

    private ProofOptions Options() => new()
    {
        TempRoot = _dir,
        Limits = Limits,
        HostEnvironment = new Dictionary<string, string> { ["PATH"] = Bin, ["PATHEXT"] = ".EXE", ["MY_API_TOKEN"] = "x" },
        IsExecutable = File.Exists,
    };

    private static Func<CommandSpec, CommandResult> Exit(int code, string stdout) =>
        spec => Result(CommandTermination.Exited, code, stdout, spec);

    private static CommandResult Result(CommandTermination t, int? code, string stdout, CommandSpec spec) => new()
    {
        Termination = t,
        ExitCode = code,
        Stdout = stdout,
        StdoutBytes = stdout.Length,
        Duration = TimeSpan.FromMilliseconds(5),
        Timeout = spec.Timeout,
        Limits = spec.Limits,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole run TMPDIR anyway.
        }
    }

    private sealed class ScriptedRunner : ICommandRunner
    {
        private readonly Queue<Func<CommandSpec, CommandResult>> _results = new();

        public List<CommandSpec> Specs { get; } = [];

        public void Enqueue(params Func<CommandSpec, CommandResult>[] results)
        {
            foreach (var r in results)
            {
                _results.Enqueue(r);
            }
        }

        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
        {
            Specs.Add(spec);
            Assert.True(Directory.Exists(CommandEnvironment.Get(spec.Environment, "TMPDIR", OperatingSystem.IsWindows())));
            return Task.FromResult(_results.Dequeue()(spec));
        }
    }
}
