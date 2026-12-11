using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Models;
using F = Kodemancer.Core.Tests.Delivery.Integration.IntegrationFixture;

namespace Kodemancer.Core.Tests.Delivery.Integration;

/// <summary>M3-22a (2): the integration's scratch checkout is fresh, so the task's approved setup prepares it before the proof.</summary>
public sealed class IntegrationSetupTests : IDisposable
{
    private static readonly IReadOnlyList<string> Setup = ["pkg install"];

    private readonly F _fx = new();

    public void Dispose() => _fx.Dispose();

    private Task<Result<IntegrationDone, IntegrationError>> Integrate(params string[] inputs) =>
        _fx.Service().IntegrateAsync(_fx.Request() with { Setup = Setup, SetupInputs = inputs }, CancellationToken.None);

    [Fact]
    public async Task Integrate_BaseMovedWithSetup_SetupRunsInTheScratchBeforeTheProof_M3_22a()
    {
        _fx.MoveBase();

        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal([Setup, F.Proof], _fx.ProofLists);
        Assert.All(_fx.ProofCalls, c => Assert.Equal(_fx.ScratchPath, c.Worktree));
    }

    [Fact]
    public async Task Integrate_SetupInputAbsentInTheCandidate_OnlyTheProofRuns_M3_22a()
    {
        _fx.MoveBase();

        var r = await Integrate("manifest.json");

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal([F.Proof], _fx.ProofLists);
    }

    [Fact]
    public async Task Integrate_SetupFailsInTheScratch_EnvironmentalBlockNoProof_M3_22a()
    {
        _fx.MoveBase();
        _fx.ProofResult = sha => F.Evidence(sha, ProofStatus.Failed);

        var r = await Integrate();

        Assert.Equal(SetupCodes.Failed, r.Error.Code);
        Assert.Equal([Setup], _fx.ProofLists);
        Assert.Equal((SetupCodes.Failed, BlockClass.Environmental), (_fx.TaskState().Block!.Code, _fx.TaskState().Block!.Class));
        Assert.Empty(_fx.IntegrationCommits());
    }

    [Fact]
    public async Task Integrate_EvidenceReused_NoSetupRuns_M3_22a()
    {
        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Empty(_fx.ProofLists);
    }
}
