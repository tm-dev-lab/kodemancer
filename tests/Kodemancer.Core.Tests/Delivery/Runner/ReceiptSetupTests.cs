using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Setup;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-22d: the receipt keeps the setup the app ran, so the "Decided alone" flyout's footer ("in the receipt") stays true.</summary>
public sealed class ReceiptSetupTests
{
    private static Receipt Build(SetupResult? setup)
    {
        var evidence = RunnerFixture.Evidence("abc", ProofStatus.Passed).Value;
        var task = new TaskState { TaskId = "T1", LastSetup = setup };
        var bytes = RunnerReceipt.Build(RunnerFixture.Spec, RunnerFixture.Doc("T1"), task, new IntegrationFacts(false, evidence), DateTimeOffset.UnixEpoch);
        return Receipt.FromJson(bytes).Value;
    }

    [Fact]
    public void Build_SetupRan_TheReceiptKeepsIt_M3_22d()
    {
        var setup = new SetupResult(SetupStatus.Passed, "npm ci", 0, null, null, DateTimeOffset.UnixEpoch);

        Assert.Equal(setup, Build(setup).Setup);
    }

    [Fact]
    public void Build_NoSetup_NoneInTheReceipt_M3_22d() => Assert.Null(Build(null).Setup);
}
