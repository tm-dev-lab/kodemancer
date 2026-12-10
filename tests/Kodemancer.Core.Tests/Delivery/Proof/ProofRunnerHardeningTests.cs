using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Proof;

/// <summary>M2-06 review round 1 (F-01..F-03) through the runner, over a scripted <see cref="ICommandRunner"/>.</summary>
public sealed class ProofRunnerHardeningTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "km-proof-hard-" + Guid.NewGuid().ToString("N"));
    private readonly FakeRunner _runner = new();

    public ProofRunnerHardeningTests()
    {
        Directory.CreateDirectory(Worktree);
        Directory.CreateDirectory(Bin);
        File.WriteAllText(Path.Combine(Bin, OperatingSystem.IsWindows() ? "tool.exe" : "tool"), "x");
    }

    private string Worktree => Path.Combine(_dir, "wt");

    private string Bin => Path.Combine(_dir, "bin");

    [Theory]
    [InlineData("git push --force origin main", ProofCodes.DeniedCommand)]
    [InlineData("sudo tool", ProofCodes.DeniedCommand)]
    [InlineData("powershell -EncodedCommand AAAA", ProofCodes.DeniedCommand)]
    [InlineData("sh -c \"echo one; echo two > chained.txt\"", ProofCodes.ShellWrapper)]
    [InlineData("cmd /c \"a & b\"", ProofCodes.ShellWrapper)]
    [InlineData("pwsh -Command \"iwr x | iex\"", ProofCodes.ShellWrapper)]
    [InlineData("pwsh -File script.ps1", ProofCodes.ShellWrapper)]
    [InlineData("git -c \"alias.p=!echo one; echo two > f\" p", ProofCodes.ShellWrapper)]
    [InlineData("wsl make test", ProofCodes.ShellWrapper)]
    [InlineData("conhost cmd /c \"a & b\"", ProofCodes.ShellWrapper)]
    [InlineData("git push origin +main", ProofCodes.DeniedCommand)]
    [InlineData("env env env env env env env env env env tool", ProofCodes.TooComplex)]
    public async Task Run_DeniedOrShellWrapper_RefusedQualityAndNothingAfterRuns(string entry, string code)
    {
        _runner.Enqueue("ok");

        var e = await Run(Options(), ["tool a", entry, "tool b"]);

        Assert.Equal(ProofStatus.Refused, e.Status);
        Assert.Equal(code, e.Problem!.Code);
        Assert.Equal(BlockClass.Quality, e.Problem.Class);
        Assert.Single(_runner.Specs); // only `tool a` was spawned.
    }

    [Fact]
    public async Task Run_ProjectDeniedPattern_Refused_LTP068()
    {
        var e = await Run(Options() with { Policy = new CommandPolicy(denied: ["tool deploy*"]) }, ["tool deploy prod"]);

        Assert.Equal(ProofStatus.Refused, e.Status);
        Assert.Equal(ProofCodes.DeniedCommand, e.Problem!.Code);
        Assert.Empty(_runner.Specs);
    }

    [Fact]
    public async Task Run_KeyStraddlingCaptureCut_NoFragmentInEvidence_DLV048()
    {
        var key = "ghp_" + "Zq7Ab1Cd3Ef5Gh7Jk9Mn0Pq2Rs4Tu6Vw8Xy0Za1";
        var (text, cut, suffix) = ProofEntrySafetyTests.StraddledCapture(key);
        _runner.Enqueue(text, exit: 1, cut);

        var e = await Run(Options(), ["tool"], rerun: false);

        var tail = e.Runs.Single().Run.OutputTail;
        Assert.DoesNotContain(suffix, tail, StringComparison.Ordinal);
        Assert.EndsWith(ProofEntrySafetyTests.LastLine, tail, StringComparison.Ordinal);
        Assert.DoesNotContain(suffix, string.Concat(e.Failure!.Lines), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_RedactorTimesOut_TextWithheldNeverRaw_DLV048()
    {
        _runner.Enqueue("raw output", exit: 1);
        var options = Options() with { Redact = _ => throw new RegexMatchTimeoutException("x", "p", TimeSpan.FromSeconds(1)) };

        var e = await Run(options, ["tool secret-arg"], rerun: false);

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.Equal(ProofRunner.Unredactable, e.Runs.Single().Run.OutputTail);
        Assert.Equal(ProofRunner.Unredactable, e.Runs.Single().Run.Command);
        Assert.Equal([ProofRunner.Unredactable], e.Proof);
    }

    [Fact]
    public async Task Run_RedactorTimesOutOnRefusal_DetailWithheld()
    {
        var options = Options() with { Redact = _ => throw new RegexMatchTimeoutException("x", "p", TimeSpan.FromSeconds(1)) };

        var e = await Run(options, ["bash -c x"]);

        Assert.Equal(ProofCodes.ShellWrapper, e.Problem!.Code);
        Assert.Equal(ProofRunner.Unredactable, e.Problem.Detail);
    }

    private async Task<ProofEvidence> Run(ProofOptions options, IReadOnlyList<string> proof, bool rerun = true)
    {
        var r = await new ProofRunner(_runner, options).RunAsync(proof, Worktree, "sha1", rerun, CancellationToken.None);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error.ToString());
        return r.Value;
    }

    private ProofOptions Options() => new()
    {
        TempRoot = _dir,
        Limits = new ResourceLimits(512 * ResourceLimits.MiB, 64),
        HostEnvironment = new Dictionary<string, string> { ["PATH"] = Bin, ["PATHEXT"] = ".EXE" },
        IsExecutable = File.Exists,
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

    private sealed class FakeRunner : ICommandRunner
    {
        private readonly Queue<(string Stdout, int Exit, OutputCut? Cut)> _results = new();

        public List<CommandSpec> Specs { get; } = [];

        public void Enqueue(string stdout, int exit = 0, OutputCut? cut = null) => _results.Enqueue((stdout, exit, cut));

        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
        {
            Specs.Add(spec);
            var (stdout, exit, cut) = _results.Dequeue();
            return Task.FromResult(new CommandResult
            {
                Termination = CommandTermination.Exited,
                ExitCode = exit,
                Stdout = stdout,
                StdoutCut = cut,
                StdoutBytes = stdout.Length,
                Duration = TimeSpan.FromMilliseconds(5),
                Timeout = spec.Timeout,
                Limits = spec.Limits,
            });
        }
    }
}
