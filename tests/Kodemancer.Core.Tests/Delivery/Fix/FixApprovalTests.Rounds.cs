using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Fix;

/// <summary>
/// M3-33 review: a feature held again after an approved fix plans a new round (the approved one is spent); a kill during an
/// approval leaves no unapproved task behind once another draft is approved; a draft that changed or went stale is refused.
/// </summary>
public sealed partial class FixApprovalTests
{
    private const string TasksFolder = ".kodemancer/specs/S1/tasks/";

    private LibGit2Sharp.Commit BranchTip => (LibGit2Sharp.Commit)_fx.Main.Repo.Lookup(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!);

    private string[] TaskFiles => [.. Directory.GetFiles(_fx.Paths.TasksDir(RunnerFixture.Spec), "*.md").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];

    [Fact]
    public async Task ApproveFix_HeldAgainAfterAnApprovedRound_RefusedUntilTheNextRoundIsPlanned()
    {
        await Held();
        Propose();
        Assert.True(Approve().IsSuccess);
        FinalAnswers(NotMet);
        Assert.Equal(HandoffCodes.HeldNotProven, (await Run()).Handoff?.Code);

        var spent = Approve(); // the plan file still holds round 1, approved

        Assert.Equal(FixCodes.NoDraft, spent.Error.Code);
        Assert.Single(_fx.State().Fixes);
        Assert.Equal(HandoffCodes.HeldNotProven, _fx.State().Handoff?.Code);
        Propose("Try once more");
        Assert.True(Approve().IsSuccess);
        Assert.Equal(2, _fx.State().Fixes.Count);
    }

    [Theory]
    [InlineData(FixCrashPoints.AfterCommitted)]
    [InlineData(FixCrashPoints.AfterFilesWritten)]
    public async Task ApproveFix_KilledThenASmallerDraftApproved_OnlyApprovedTasksRemain(string point)
    {
        await Held();
        Propose("First step", "Second step"); // T3 and T4
        Assert.Throws<InvalidOperationException>(() => Approve(p => { if (p == point) throw new InvalidOperationException("killed"); }));

        var feature = FixFeature.Load(_fx.Main, _fx.Paths, RunnerFixture.Spec).Value;
        Assert.DoesNotContain("T3", feature.TakenIds); // the interrupted approval's files are not the feature's tasks
        Assert.DoesNotContain("T3", feature.FileIds);
        Assert.DoesNotContain(feature.Tasks, t => t.Id == "T3");
        Assert.DoesNotContain("T3", FixPlannerSession.Brief(Path.GetDirectoryName(_fx.Paths.Root)!, feature, FixPlanState.Start(RunnerFixture.Spec, 1)), StringComparison.Ordinal);
        var draft = Propose("One other step"); // "Ask for changes": a new draft, T3 again with other content

        var approved = Approve();

        Assert.True(approved.IsSuccess, approved.ToString());
        Assert.Equal(["T1", "T3"], TaskFiles);
        Assert.Equal(draft.Tasks[0].Content, File.ReadAllText(_fx.Paths.TaskFile(RunnerFixture.Spec, "T3")));
        Assert.Null(BranchTip[TasksFolder + "T4.md"]); // gone from the branch too
        Assert.Equal(draft.Tasks[0].Content, ((LibGit2Sharp.Blob)BranchTip[TasksFolder + "T3.md"].Target).GetContentText());
        Assert.Equal(["T3"], Assert.Single(_fx.State().Fixes).TaskIds);
        Assert.DoesNotContain(_fx.State().Tasks, t => t.TaskId == "T4");
        var report = await Run();
        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.True(report.Handoff?.IsDelivered, report.Handoff?.Detail);
    }

    [Fact]
    public async Task ApproveFix_DraftChangedSinceShown_RefusedAndNothingChanged()
    {
        await Held();
        var shown = Propose().Fingerprint();
        Propose("Another step"); // changed in another window
        var tip = BranchTip.Sha;

        var refused = _fx.Runner(Guided).ApproveFix(RunnerFixture.Spec, "Ana", shown);

        Assert.Equal(FixCodes.DraftChanged, refused.Error.Code);
        Assert.Empty(_fx.State().Fixes);
        Assert.Equal(tip, BranchTip.Sha);
        var now = new FixPlanStore(_fx.Paths, RunnerFixture.Spec).Load().Value!.Draft!.Fingerprint();
        Assert.True(_fx.Runner(Guided).ApproveFix(RunnerFixture.Spec, "Ana", now).IsSuccess);
    }

    [Fact]
    public async Task ApproveFix_DraftOfAnotherRoundOrTakenId_RefusedAsStale()
    {
        await Held();
        var draft = Propose();
        var store = new FixPlanStore(_fx.Paths, RunnerFixture.Spec);
        var plan = store.Load().Value!;
        Assert.Null(store.Save(plan with { Round = 3 }));
        Assert.Equal(FixCodes.DraftStale, Approve().Error.Code);

        var taken = draft with { Tasks = [new FixTaskFile("T1", draft.Tasks[0].Content.Replace("id: T3", "id: T1", StringComparison.Ordinal))] };
        Assert.Null(store.Save(plan with { Draft = taken }));
        Assert.Equal(FixCodes.DraftStale, Approve().Error.Code);
        Assert.Empty(_fx.State().Fixes);
        Assert.Equal(HandoffCodes.HeldNotProven, _fx.State().Handoff?.Code);
    }
}
