using System.Text;
using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Delivery.Runner;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Fix;

/// <summary>
/// M3-33 (owner, 2026-12-11): a fix planned for a held feature joins the same feature. Approving it adds its tasks (files committed
/// on the feature's branch, states with their hashes), reopens the feature and re-arms the final check; the next run builds the
/// tasks like any other and checks every goal again. A proven feature is handed off; one still not proven stays held, with no
/// automatic fix proposed again. The user's branch (<c>trunk</c>) moves only after a passing check (BLUEPRINT §4.1).
/// </summary>
public sealed partial class FixApprovalTests : IDisposable
{
    private const string Trunk = "refs/heads/trunk";
    private readonly RunnerFixture _fx = new();
    private readonly string _start;

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    private static readonly RunnerOptions Guided = new() { FinalVerification = true };

    private static readonly string[] Goal = ["It works end to end"];
    private static readonly string[] Src = ["src/**"];
    private static readonly string[] G1 = ["G1"];
    private static readonly string[] OnlyT1 = ["T1"];
    private static readonly string[] T1AndT3 = ["T1", "T3"];

    public FixApprovalTests()
    {
        _fx.Approve("T1");
        _start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, GitRefs.Absent, _start, "test", WorktreeFixture.Identity).IsSuccess);
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = _start }, loaded.Hash).IsSuccess);
        Write(_fx.Paths.SpecFile(RunnerFixture.Spec), "---\nid: S1\ntitle: Spec\nstatus: IN_PROGRESS\n---\n## Context\nc\n## Approach\na\n## Assumptions\n- none\n"
            + "## Global Acceptance Criteria\n1. It works end to end\n");
        Write(_fx.Paths.TaskFile(RunnerFixture.Spec, "T1"), new FixTaskFields("T1", "Build it", ["It builds"], ["src/**"], RunnerFixture.Proof, TaskTier.Normal, ["G1"])
            .Render("T1", []));
    }

    public void Dispose() => _fx.Dispose();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string? TrunkTip => GitRefs.Tip(_fx.Main, Trunk).Value;

    private int FinalCalls => _fx.Reviewer.Calls.Count(c => c.Task.Id == FinalVerification.ScratchId);

    private static ReviewSessionResult NotMet(ReviewRequest r) =>
        FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, [])) with { NotMetCriteria = [1] };

    private void FinalAnswers(params Func<ReviewRequest, ReviewSessionResult>[] final)
    {
        var queue = new Queue<Func<ReviewRequest, ReviewSessionResult>>(final);
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId && queue.Count > 0 ? queue.Dequeue()(r) : FakeReviewer.Approve(r);
    }

    /// <summary>The run as the app composes it: the task files of the checkout (the fix's included, with their real hashes).</summary>
    private Task<RunReport> Run(RunnerOptions? options = null, Action<string>? crash = null)
    {
        var tasks = Directory.GetFiles(_fx.Paths.TasksDir(RunnerFixture.Spec), "*.md").Order(StringComparer.Ordinal).Select(f =>
        {
            var doc = TaskDocument.Parse(File.ReadAllText(f)).Value;
            return doc.Id == "T1" ? RunnerFixture.Task(T1) : RunnerFixture.Task(doc, AtomicFile.Hash(File.ReadAllBytes(f)));
        }).ToList();
        var o = options ?? Guided;
        return _fx.Runner(crash is null ? o : o with { CrashPoint = crash }).RunAsync(RunnerFixture.Spec, tasks, CancellationToken.None, Spec);
    }

    /// <summary>Guided: the automatic fix T2 runs and does not help, so the feature is held as not proven.</summary>
    private async Task Held()
    {
        FinalAnswers(NotMet, NotMet);
        var report = await Run();
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code);
    }

    public static JsonElement FixArgs(params string[] titles) => JsonSerializer.SerializeToElement(new
    {
        title = "Make it work end to end",
        explanation = "The last step was missing.\n\nI propose one task that adds it.",
        looked_at = "Read the export and the first fix",
        tasks = (titles.Length == 0 ? ["Add the missing step"] : titles).Select(t => new
        {
            title = t, objective = "Add the step.", criteria = Goal, scope = Src,
            proof = RunnerFixture.Proof, tier = "normal", covers = G1,
        }),
    });

    /// <summary>The proposal as the fix planner saves it (its tool's validation, the feature's ids and check).</summary>
    private FixDraft Propose(params string[] titles)
    {
        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;
        var draft = WriteFixTool.Validate(FixArgs(titles), feature.TakenIds, feature.FileIds, feature.Check);
        Assert.True(draft.IsSuccess, string.Join("; ", draft.IsSuccess ? [] : draft.Error.Select(e => e.Detail)));
        var store = new FixPlanStore(_fx.Paths, RunnerFixture.Spec);
        Assert.True(store.Load().IsSuccess);
        Assert.Null(store.Save(FixPlanState.Start(RunnerFixture.Spec, _fx.State().Fixes.Count + 1) with { Draft = draft.Value }));
        return draft.Value;
    }

    private Result<FixRound, DeliveryError> Approve(Action<string>? crash = null) =>
        _fx.Runner(crash is null ? Guided : Guided with { CrashPoint = crash }).ApproveFix(RunnerFixture.Spec, "Ana");

    [Fact]
    public async Task ApproveFix_HeldFeature_AddsTasksToTheSameFeatureAndReopensIt()
    {
        await Held();
        var tipBefore = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        var draft = Propose();

        var approved = Approve();

        Assert.True(approved.IsSuccess, approved.ToString());
        Assert.Equal("T3", Assert.Single(draft.Tasks).TaskId); // after T1 and the automatic fix T2
        Assert.Equal(OnlyT1, TaskDocument.Parse(draft.Tasks[0].Content).Value.DependsOn); // the file tasks; T2 is in the state only
        var s = _fx.State();
        Assert.Equal(SpecStatus.InProgress, s.Status);
        Assert.True(s.Delivering);
        Assert.Null(s.Handoff);
        Assert.Equal(FinalVerificationStatus.FixPlanned, s.Final!.Status);
        Assert.Equal("T2", s.Final.Fix!.Id); // the automatic fix stays part of the feature
        var round = Assert.Single(s.Fixes);
        Assert.Equal((1, "Make it work end to end", "Ana"), (round.Round, round.Title, round.ApprovedBy));
        Assert.Equal(["T3"], round.TaskIds);
        var t3 = _fx.TaskState("T3");
        Assert.Equal(DeliveryTaskStatus.Todo, t3.Status);
        Assert.Equal(AtomicFile.Hash(Encoding.UTF8.GetBytes(draft.Tasks[0].Content)), t3.ApprovalHash);
        Assert.Equal(draft.Tasks[0].Content, File.ReadAllText(_fx.Paths.TaskFile(RunnerFixture.Spec, "T3")));
        var tip = (LibGit2Sharp.Commit)_fx.Main.Repo.Lookup(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!);
        Assert.Equal(tipBefore, tip.Parents.Single().Sha); // one commit on the feature's branch, with the task file
        Assert.StartsWith("fix(S1): fix 1 approved", tip.MessageShort, StringComparison.Ordinal);
        Assert.NotNull(tip[".kodemancer/specs/S1/tasks/T3.md"]);
        Assert.True(new FixPlanStore(_fx.Paths, RunnerFixture.Spec).Load().Value!.Approved);
        Assert.Equal(_start, TrunkTip);
    }

    [Fact]
    public async Task Run_ApprovedFixProven_BuildsTheFixChecksEveryGoalAgainAndHandsOff()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);
        var finalCalls = FinalCalls;

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Contains(_fx.Executor.Calls, c => c.Request.Brief.Task.Id == "T3");
        Assert.NotNull(_fx.IntegrationCommit("T3"));
        Assert.Equal(finalCalls + 1, FinalCalls);
        Assert.Equal(["It works end to end"], _fx.Reviewer.Calls.Last(c => c.Task.Id == FinalVerification.ScratchId).Task.Criteria);
        Assert.Equal(FinalVerificationStatus.Passed, _fx.State().Final!.Status);
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.True(report.Handoff?.IsDelivered, report.Handoff?.Detail);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, TrunkTip); // delivered through the existing hand-off
    }

    [Fact]
    public async Task Run_ApprovedFixStillNotProven_StaysHeldAndProposesNoAutomaticFix()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);
        FinalAnswers(NotMet);

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code);
        Assert.Equal(FinalVerificationStatus.Failed, _fx.State().Final!.Status);
        Assert.Equal("T2", _fx.State().Final!.Fix!.Id); // no new automatic fix task
        Assert.Equal(_start, TrunkTip);

        // A second round: the new tasks come after the first fix's.
        var second = Propose("Try once more");
        Assert.Equal("T4", second.Tasks[0].TaskId);
        Assert.Equal(T1AndT3, TaskDocument.Parse(second.Tasks[0].Content).Value.DependsOn);
        Assert.True(Approve().IsSuccess);
        Assert.Equal(2, _fx.State().Fixes.Count);
    }

    [Fact]
    public async Task Run_ApprovedFixCheckCannotRun_StaysHeldUncheckedAndRechecksWithoutAutomaticFix()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId
            ? FakeReviewer.Result(ReviewSessionStatus.Failed, r, null) : FakeReviewer.Approve(r);

        var report = await Run();
        Assert.Equal(HandoffCodes.HeldNotChecked, report.Handoff?.Code);
        Assert.Equal(_start, TrunkTip);

        FinalAnswers(NotMet);
        var again = await Run();
        Assert.Equal(HandoffCodes.HeldNotProven, again.Handoff?.Code); // durable: the planned fix means no automatic fix now
        Assert.Equal(FinalVerificationStatus.Failed, _fx.State().Final!.Status);
    }

    [Fact]
    public async Task Run_ApprovedFixWithoutFinalCheck_NeverHandsOff()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);

        var report = await Run(new RunnerOptions()); // the command line without --final-verification

        Assert.Equal(HandoffCodes.HeldNotChecked, report.Handoff?.Code);
        Assert.Equal(_start, TrunkTip);
    }

    [Theory]
    [MemberData(nameof(CrashPoints))]
    public async Task ApproveFix_KilledAtEachStep_ApprovingAgainFinishesTheSameRoundOnce(string point)
    {
        await Held();
        Propose();
        var tipBefore = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;

        Assert.Throws<InvalidOperationException>(() => Approve(p => { if (p == point) throw new InvalidOperationException("killed"); }));
        var again = Approve();

        Assert.True(again.IsSuccess, again.ToString());
        Assert.Single(_fx.State().Fixes);
        Assert.Single(_fx.State().Tasks, t => t.TaskId == "T3");
        var tip = (LibGit2Sharp.Commit)_fx.Main.Repo.Lookup(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!);
        Assert.Equal(tipBefore, tip.Parents.Single().Sha); // committed once
        var report = await Run();
        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
    }

    public static TheoryData<string> CrashPoints() => [.. FixCrashPoints.All];

    [Fact]
    public async Task Run_KilledWhileBuildingTheFix_ResumesAndDelivers()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(crash: p =>
        {
            if (p == RunnerCrashPoints.AfterExecutorPersisted)
                throw new InvalidOperationException("killed");
        }));
        Assert.Equal(SpecStatus.InProgress, _fx.State().Status);
        Assert.Equal(_start, TrunkTip);

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.True(report.Handoff?.IsDelivered);
    }

    [Fact]
    public async Task ApproveFix_NotHeldOrNoDraft_Refused()
    {
        Assert.Equal(FixCodes.NoDraft, Approve().Error.Code);
        Assert.Equal(FixCodes.NotHeld, FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Error.Code); // not even completed

        await Held();
        Assert.Equal(FixCodes.NoDraft, Approve().Error.Code);
        Propose();
        Assert.True(Approve().IsSuccess);
        Assert.True(Approve().IsSuccess); // approving twice is the same round
        Assert.Single(_fx.State().Fixes);
        Assert.Equal(FixCodes.NotHeld, FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Error.Code); // reopened
    }

    [Fact]
    public async Task ApproveFix_AnotherFeatureActive_RefusedAndNothingChanged()
    {
        await Held();
        Propose();
        var other = new SpecState { SpecId = "S2", Status = SpecStatus.InProgress, Delivering = true, Tasks = [new TaskState { TaskId = "T1" }] };
        Assert.True(_fx.Store.Save(other, null).IsSuccess);
        var tip = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value;

        var refused = Approve();

        Assert.Equal(RunnerCodes.AnotherFeatureActive, refused.Error.Code); // M2-29: one feature delivers at a time
        Assert.Empty(_fx.State().Fixes);
        Assert.Equal(tip, GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value);
        Assert.Equal(HandoffCodes.HeldNotProven, _fx.State().Handoff?.Code);
    }

    [Fact]
    public async Task ApproveFix_CheckCouldNotRun_NothingToFix()
    {
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId
            ? FakeReviewer.Result(ReviewSessionStatus.Failed, r, null) : FakeReviewer.Approve(r);
        var report = await Run();
        Assert.Equal(HandoffCodes.HeldNotChecked, report.Handoff?.Code);

        Assert.Equal(FixCodes.NotHeld, FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Error.Code);
    }

    [Fact]
    public async Task WriteFixTool_TooManyTasksOrBadFields_RefusedWithCodes()
    {
        await Held();
        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;

        var many = WriteFixTool.Validate(FixArgs("a", "b", "c", "d"), feature.TakenIds, feature.FileIds, feature.Check);
        var empty = WriteFixTool.Validate(JsonSerializer.SerializeToElement(new { title = "", explanation = "x", looked_at = "y", tasks = Array.Empty<object>() }),
            feature.TakenIds, feature.FileIds, feature.Check);

        Assert.All(many.Error, e => Assert.Equal(FixCodes.Invalid, e.Code));
        Assert.Contains(empty.Error, e => e.Detail.Contains("`title`", StringComparison.Ordinal));
    }
}
