using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Tests.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Fix;

/// <summary>
/// M3-22a (review F-01): a fix task's workspace is prepared like any other task's. Its setup is in its file, so approving the fix
/// approves it under the same hash; a fix planner that gives none gets the feature's own setup.
/// </summary>
public sealed partial class FixApprovalTests
{
    private static readonly string[] FeatureSetup = ["pkg install"];
    private static readonly string[] OwnSetup = ["pkg ci"];
    private static readonly string[] OwnInputs = ["deps.lock"];

    /// <summary>The feature's task file as approved with a setup line (the run builds T1 from it too).</summary>
    private void T1WithSetup() => Write(_fx.Paths.TaskFile(RunnerFixture.Spec, "T1"),
        new FixTaskFields("T1", "Build it", ["It builds"], ["src/**"], RunnerFixture.Proof, TaskTier.Normal, ["G1"]) { Setup = FeatureSetup }
            .Render("T1", []));

    private static JsonElement FixArgsWithSetup(string[] setup, string[] inputs) => JsonSerializer.SerializeToElement(new
    {
        title = "Make it work end to end",
        explanation = "The last step was missing.",
        looked_at = "Read the export",
        tasks = new[] { new { title = "Add the missing step", objective = "Add the step.", criteria = Goal, scope = Src, proof = RunnerFixture.Proof, tier = "normal", covers = G1, setup, setup_inputs = inputs } },
    });

    [Fact]
    public async Task Validate_FixPlannerGivesNoSetup_InheritsTheFeaturesIntoTheApprovedFile_M3_22a()
    {
        await Held();
        T1WithSetup();
        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;

        var draft = WriteFixTool.Validate(FixArgs(), feature.TakenIds, feature.FileIds, feature.Check, feature.InheritedSetup).Value;

        var doc = TaskDocument.Parse(draft.Tasks[0].Content).Value; // the file the approval hash covers
        Assert.Equal(FeatureSetup, doc.Setup);
        Assert.Empty(doc.SetupInputs);
    }

    [Fact]
    public async Task Validate_FixPlannerGivesItsOwnSetup_KeptAndCheckedLikeAPlan_M3_22a()
    {
        await Held();
        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;

        var own = WriteFixTool.Validate(FixArgsWithSetup(OwnSetup, OwnInputs), feature.TakenIds, feature.FileIds, feature.Check,
            new FixSetup(FeatureSetup, [])).Value;
        var bad = WriteFixTool.Validate(FixArgsWithSetup(["pkg ci && pkg test"], ["../outside.lock"]), feature.TakenIds, feature.FileIds, feature.Check);

        var doc = TaskDocument.Parse(own.Tasks[0].Content).Value;
        Assert.Equal(OwnSetup, doc.Setup);
        Assert.Equal(OwnInputs, doc.SetupInputs);
        Assert.Contains(bad.Error, e => e.Code == PlanCodes.ProofShellOperator && e.Detail.Contains("setup", StringComparison.Ordinal));
        Assert.Contains(bad.Error, e => e.Code == PlanCodes.SetupInputInvalid);
    }

    [Fact]
    public async Task Run_ApprovedFixInheritsSetup_RunsItBeforeTheSessionAndBeforeTheProof_M3_22a()
    {
        await Held();
        T1WithSetup();
        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;
        var draft = WriteFixTool.Validate(FixArgs(), feature.TakenIds, feature.FileIds, feature.Check, feature.InheritedSetup).Value;
        var store = new FixPlanStore(_fx.Paths, RunnerFixture.Spec);
        Assert.True(store.Load().IsSuccess);
        Assert.Null(store.Save(FixPlanState.Start(RunnerFixture.Spec, 1) with { Draft = draft }));
        Assert.True(Approve().IsSuccess);
        var before = _fx.ProofFake.Lists.Count;
        var atSession = -1;
        _fx.Executor.Script.Enqueue(r => { atSession = _fx.ProofFake.Lists.Count; return _fx.Executor.Work(r); });

        await Run();

        Assert.Equal("T3", _fx.Executor.Calls[^1].Request.Brief.Task.Id);
        Assert.Equal(FeatureSetup, _fx.ProofFake.Lists[before]); // before the fix task's session
        Assert.Equal(before + 1, atSession);
        Assert.Equal(RunnerFixture.Proof, _fx.ProofFake.Lists[before + 1]); // the task's own proof, with no second setup (inputs unchanged)
        Assert.NotNull(_fx.IntegrationCommit("T3"));
        Assert.Equal(Core.Delivery.Setup.SetupStatus.Passed, _fx.TaskState("T3").LastSetup!.Status);
    }
}
