using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Proof;

/// <summary>
/// Real spawns through the OS runner (Job Object on Windows, checked by CI): <c>dotnet</c> exists on both OSes;
/// the timeout uses <c>ping</c> on Windows and <c>sleep</c> elsewhere.
/// </summary>
public sealed class ProofRunnerRealProcessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "km-proof-real-" + Guid.NewGuid().ToString("N"));

    public ProofRunnerRealProcessTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public async Task Run_DotnetVersion_PassesWithOutput()
    {
        var e = await Run(["dotnet --version"], TimeSpan.FromSeconds(120));

        Assert.Equal(ProofStatus.Passed, e.Status);
        var run = e.Runs.Single().Run;
        Assert.Equal(0, run.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(run.OutputTail));
        Assert.Empty(e.Warnings);
    }

    [Fact]
    public async Task Run_HangingCommand_TimesOutAsFailure_DLV032()
    {
        var entry = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";

        var e = await Run([entry], TimeSpan.FromSeconds(2));

        Assert.Equal(ProofStatus.Failed, e.Status);
        Assert.True(e.Runs.Single().Run.TimedOut);
        Assert.True(e.Failure!.TimedOut);
        Assert.False(e.RerunUsed);
    }

    [Fact]
    public async Task Run_UnknownProgram_MissingProgram_DLV039()
    {
        var e = await Run(["km-no-such-program-zz --help"], TimeSpan.FromSeconds(30));

        Assert.Equal(ProofStatus.MissingProgram, e.Status);
        Assert.Equal(BlockClass.Environmental, e.Problem!.Class);
        Assert.Contains("km-no-such-program-zz", e.Problem.Detail, StringComparison.Ordinal);
    }

    private async Task<ProofEvidence> Run(IReadOnlyList<string> proof, TimeSpan timeout)
    {
        var options = new ProofOptions { Timeout = timeout, TempRoot = _dir };
        var r = await new ProofRunner(CommandRunners.ForCurrentOs(), options).RunAsync(proof, _dir, "sha1", true, CancellationToken.None);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error.ToString());
        return r.Value;
    }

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
}
