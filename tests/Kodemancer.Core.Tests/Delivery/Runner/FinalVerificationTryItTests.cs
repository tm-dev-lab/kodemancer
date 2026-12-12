using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.TryIt;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22i: the final check confirms the approved "How to try it" on its clean copy of the tip, in the same pass as the goals, and
/// saves it with the verdict; what it cannot find is dropped and said as a warning, never kept.
/// </summary>
public sealed class FinalVerificationTryItTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly RunnerOptions Guided = new() { FinalVerification = true };

    public FinalVerificationTryItTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private static SpecDocument Spec(TryItPlan? tryIt) => new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []) { TryIt = tryIt };

    private Task<RunReport> Run(TryItPlan? tryIt, TaskDocument? task = null)
        => _fx.Runner(Guided).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(task ?? T1)], CancellationToken.None, Spec(tryIt));

    [Fact]
    public async Task Run_ProofCommandTheCheckRan_IsSavedWithTheVerdict()
    {
        var report = await Run(new TryItPlan(TryItKind.None, "Nothing to run.") { Area = "the code", WhyNothing = "An internal change.", ProofCommand = "dotnet test" });

        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        var saved = _fx.State().Final!.TryIt;
        Assert.Equal(TryItKind.None, saved?.Kind);
        Assert.Equal("dotnet test", saved?.ProofCommand);
        Assert.DoesNotContain(report.Warnings, w => w.Code == RunnerCodes.TryItCorrected);
    }

    [Fact]
    public async Task Run_StepsTheProjectDoesNotHave_AreDropped_AndSaid()
    {
        var report = await Run(new TryItPlan(TryItKind.Run, "Start it.") { Steps = [new TryItStep("Start the app", "made-up start")] });

        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.Null(_fx.State().Final!.TryIt);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.TryItCorrected && w.Detail.Contains("made-up start", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_PlanWithoutTryIt_SavesNone()
    {
        await Run(null);

        Assert.Null(_fx.State().Final!.TryIt);
    }

    [Fact]
    public async Task Run_SetupThatDidNotRun_DoesNotVouchForItsCommand_ReviewF03()
    {
        // The setup reads package.json, which the finished work does not have: the final check skips it, so it never ran here.
        var withSetup = T1 with { Setup = ["npm install"], SetupInputs = ["package.json"] };

        var report = await Run(new TryItPlan(TryItKind.Run, "Install it.") { Steps = [new TryItStep("Install", "npm install", null)] }, withSetup);

        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.Null(_fx.State().Final!.TryIt);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.TryItCorrected && w.Detail.Contains("npm install", StringComparison.Ordinal));
    }
}
