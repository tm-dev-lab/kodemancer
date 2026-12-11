using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Delivery.Runner;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Fix;

/// <summary>
/// M3-33: the fix planner on a held feature, with the fake model backend (no real model). It reads the finished work in a scratch
/// worktree that is always removed, proposes the fix through <c>write_fix</c> only, saves it with its plain-words explanation
/// and its own spend, and takes "Ask for changes". It never plans for a feature that is not held for an unmet goal.
/// </summary>
public sealed class FixPlannerSessionTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    public FixPlannerSessionTests()
    {
        _fx.Approve("T1");
        var specFile = _fx.Paths.SpecFile(RunnerFixture.Spec);
        Directory.CreateDirectory(_fx.Paths.TasksDir(RunnerFixture.Spec));
        File.WriteAllText(specFile, "---\nid: S1\ntitle: Spec\nstatus: IN_PROGRESS\n---\n## Context\nc\n## Approach\na\n## Assumptions\n- none\n"
            + "## Global Acceptance Criteria\n1. It works end to end\n");
        File.WriteAllText(_fx.Paths.TaskFile(RunnerFixture.Spec, "T1"),
            new FixTaskFields("T1", "Build it", ["It builds"], ["src/**"], RunnerFixture.Proof, TaskTier.Normal, ["G1"]).Render("T1", []));
    }

    public void Dispose() => _fx.Dispose();

    private async Task Held()
    {
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId
            ? FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, [])) with
            {
                NotMetCriteria = [1],
            }
            : FakeReviewer.Approve(r);
        var report = await _fx.Runner(new RunnerOptions { FinalVerification = true })
            .RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None, Spec);
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code);
    }

    private (FixPlannerSession Session, FakeModelBackend Backend) Session(params ScriptedTurn[] turns)
    {
        var backend = new FakeModelBackend(turns);
        var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", backend);
        return (new FixPlannerSession(_fx.Main, _fx.Layout, Git.Worktrees.WorktreeFixture.Identity, _ => model), backend);
    }

    private static ScriptedTurn WriteFix(params string[] titles) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, WriteFixTool.ToolName, JsonSerializer.Serialize(FixApprovalTests.FixArgs(titles)))]);

    private FixPlanState? Plan() => new FixPlanStore(_fx.Paths, RunnerFixture.Spec).Load().Value;

    [Fact]
    public async Task RunAsync_HeldFeature_ProposesTheFixWithItsExplanationOnTheFinishedWork()
    {
        await Held();
        var (session, backend) = Session(WriteFix(), ScriptedTurn.FromText("Fix proposed."));

        var r = await session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(FixPlannerPrompt.Text, backend.Requests[0].Messages[0].Text);
        var opening = backend.Requests[0].Messages[1].Text;
        Assert.Contains("Not met: G1: It works end to end", opening, StringComparison.Ordinal);
        Assert.Contains("T2 was built and did not make the goals hold", opening, StringComparison.Ordinal); // the automatic fix
        Assert.Equal(["list_dir", "read_file", "search", WriteFixTool.ToolName], backend.Requests[0].Tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        var plan = Plan()!;
        Assert.Equal(1, plan.Round);
        Assert.Equal("Make it work end to end", plan.Draft!.Title);
        Assert.StartsWith("The last step was missing.", plan.Draft.Explanation, StringComparison.Ordinal);
        Assert.Equal("T3", Assert.Single(plan.Draft.Tasks).TaskId);
        Assert.False(plan.Approved);
        Assert.False(_fx.WorktreeExists(FixPlannerSession.ScratchId));
        Assert.False(File.Exists(_fx.Paths.TaskFile(RunnerFixture.Spec, "T3"))); // nothing joins the feature before approval
        Assert.Contains("\"role\":\"fix_planner\"", File.ReadAllText(_fx.SpendFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_AskForChanges_KeepsTheChangeAndProposesAgain()
    {
        await Held();
        await Session(WriteFix(), ScriptedTurn.FromText("Done.")).Session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default);
        var (session, backend) = Session(WriteFix("Name the file after today's date"), ScriptedTurn.FromText("Done."));

        var r = await session.RunAsync(new FixPlanRequest(RunnerFixture.Spec, "name the file after today's date"), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Contains("name the file after today's date", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("## Your current proposal", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(["name the file after today's date"], Plan()!.Changes);
        Assert.Equal("Name the file after today's date", Plan()!.Draft!.Tasks[0].Content.Split('\n')[2]["title: ".Length..].Trim('"'));
        Assert.Equal(2, Plan()!.Turns);
    }

    [Fact]
    public async Task RunAsync_ResumedWithAProposal_CallsNoModel()
    {
        await Held();
        await Session(WriteFix(), ScriptedTurn.FromText("Done.")).Session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default);
        var (session, backend) = Session();

        Assert.Equal(PlannerEnd.Planned, (await session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default)).End);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public async Task RunAsync_EndsWithoutAProposal_SaysSo()
    {
        await Held();
        var r = await Session(ScriptedTurn.FromText("I could not.")).Session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default);

        Assert.Equal(PlannerEnd.PlanHasErrors, r.End);
        Assert.Equal(FixCodes.Missing, r.Code);
        Assert.Null(Plan()!.Draft);
    }

    [Fact]
    public async Task RunAsync_NotHeld_RefusedBeforeAnyModelCall()
    {
        var (session, backend) = Session(WriteFix());

        var r = await session.RunAsync(new FixPlanRequest(RunnerFixture.Spec), default);

        Assert.Equal(FixCodes.NotHeld, r.Code);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public void Prompt_StaysShortAndNamesNoTool() =>
        Assert.True(FixPlannerPrompt.Text.Split('\n').Length <= FixPlannerPrompt.MaxLines);
}
