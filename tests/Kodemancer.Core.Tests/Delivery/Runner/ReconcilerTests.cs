using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>The pure planner (DLV-080/081): (state, Git view) to actions, flags and the sweep decision.</summary>
public sealed class ReconcilerTests
{
    private const string Base = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Tip = "1111111111111111111111111111111111111111";
    private const string Commit = "cccccccccccccccccccccccccccccccccccccccc";

    private static readonly Dictionary<string, TaskTier> Tiers = new() { ["T1"] = TaskTier.Normal };

    private static ReconcilePlan Plan(TaskState task, TaskGitView git, string? baseTip = Base, bool otherRunLive = false) =>
        Reconciler.Plan([task], Tiers, new GitView(baseTip, [git], otherRunLive));

    private static TaskState T(DTS status, string? reviewed = null) => new() { TaskId = "T1", Status = status, ReviewedSha = reviewed };

    [Fact]
    public void Plan_NoBase_OnlyFlagsAndSuspendsTheSweep_DLV082()
    {
        var plan = Plan(T(DTS.Done), new("T1", null, null, WorktreeView.Absent), baseTip: null);

        Assert.Empty(plan.Actions);
        Assert.False(plan.SweepAllowed);
        Assert.Equal(ReconcileCodes.BaseUnknown, Assert.Single(plan.Flags).Code);
    }

    [Theory]
    [InlineData(DTS.Todo)]
    [InlineData(DTS.Blocked)]
    [InlineData(DTS.NeedsYou)]
    [InlineData(DTS.Integrating)]
    public void Plan_CommitOnBase_MarksDoneThenCleansUp_DLV001(DTS status)
    {
        var plan = Plan(T(status, Tip) with { Block = new BlockInfo("x", BlockClass.Quality, "x") }, new("T1", Commit, Tip, WorktreeView.Clean));

        Assert.Equal([ReconcileKind.MarkDone, ReconcileKind.Cleanup], plan.Actions.Select(a => a.Kind));
        Assert.Equal(DTS.Done, plan.Actions[0].Next!.Status);
        Assert.Null(plan.Actions[0].Next!.Block);
    }

    [Theory]
    [InlineData(WorktreeView.Dirty)]
    [InlineData(WorktreeView.Unregistered)]
    public void Plan_IntegratedWithDirtyOrUnverifiedWorktree_FlagsAndNeverCleans(WorktreeView worktree)
    {
        var plan = Plan(T(DTS.Done), new("T1", Commit, Tip, worktree));

        Assert.Empty(plan.Actions);
        Assert.Equal(ReconcileCodes.WorktreeKept, Assert.Single(plan.Flags).Code);
    }

    [Theory]
    [InlineData(WorktreeView.Clean, Tip)]
    [InlineData(WorktreeView.Absent, Tip)]
    [InlineData(WorktreeView.Removing, Tip)]
    [InlineData(WorktreeView.Clean, null)]
    public void Plan_IntegratedButTipNotTheReviewedWork_KeepsTheBranchAndFlags_RCN01(WorktreeView worktree, string? reviewed)
    {
        var plan = Plan(T(DTS.Done, reviewed), new("T1", Commit, Base, worktree));

        Assert.Empty(plan.Actions);
        Assert.Equal(ReconcileCodes.BranchKept, Assert.Single(plan.Flags).Code);
    }

    [Fact]
    public void Plan_DoneWithoutCommitAndTipIsReviewed_ReopensApproved()
    {
        var action = Assert.Single(Plan(T(DTS.Done, reviewed: Tip), new("T1", null, Tip, WorktreeView.Clean)).Actions);

        Assert.Equal((ReconcileKind.Reopen, DTS.Approved), (action.Kind, action.Next!.Status));
    }

    [Fact]
    public void Plan_DoneWithoutCommitAndNewerTip_ReopensInReview()
    {
        var action = Assert.Single(Plan(T(DTS.Done, reviewed: Base), new("T1", null, Tip, WorktreeView.Clean)).Actions);

        Assert.Equal((ReconcileKind.Reopen, DTS.InReview), (action.Kind, action.Next!.Status));
    }

    [Fact]
    public void Plan_DoneWithoutCommitOrBranch_BlocksWithOptions()
    {
        var action = Assert.Single(Plan(T(DTS.Done, reviewed: Tip), new("T1", null, null, WorktreeView.Absent)).Actions);

        Assert.Equal(ReconcileKind.Block, action.Kind);
        Assert.Equal(RunnerCodes.DoneWithoutCommit, action.Next!.Block!.Code);
        Assert.NotEmpty(action.Next.Block.Options);
    }

    [Theory]
    [InlineData(DTS.InReview)]
    [InlineData(DTS.Approved)]
    public void Plan_ReviewedWorkWithoutBranch_Blocks(DTS status)
    {
        var action = Assert.Single(Plan(T(status, reviewed: Tip), new("T1", null, null, WorktreeView.Absent)).Actions);

        Assert.Equal(IntegrationCodes.BranchMissing, action.Next!.Block!.Code);
    }

    [Fact]
    public void Plan_IntegratingWithoutCommit_StaysForTheGuards_ch03q1()
    {
        var plan = Plan(T(DTS.Integrating, reviewed: Tip), new("T1", null, Tip, WorktreeView.Clean));

        Assert.Empty(plan.Actions);
        Assert.Empty(plan.Flags);
    }

    [Fact]
    public void Plan_InProgressDirty_CommitsWipWithProgress_RPL022()
    {
        var fresh = Assert.Single(Plan(T(DTS.InProgress), new("T1", null, Tip, WorktreeView.Dirty)).Actions);
        var kept = Assert.Single(Plan(T(DTS.InProgress) with { Progress = "mine" }, new("T1", null, Tip, WorktreeView.Dirty)).Actions);

        Assert.Equal((ReconcileKind.CommitWip, Reconciler.KilledSessionProgress), (fresh.Kind, fresh.Next!.Progress));
        Assert.Equal("mine", kept.Next!.Progress);
    }

    [Fact]
    public void Plan_OtherSpecRunLive_SuspendsTheSweep()
    {
        Assert.True(Plan(T(DTS.Todo), new("T1", null, null, WorktreeView.Absent)).SweepAllowed);
        Assert.False(Plan(T(DTS.Todo), new("T1", null, null, WorktreeView.Absent), otherRunLive: true).SweepAllowed);
    }

    [Fact]
    public void Plan_TwiceOnTheSameInput_SameActions()
    {
        var git = new TaskGitView("T1", Commit, Tip, WorktreeView.Clean);

        Assert.Equal(Plan(T(DTS.Blocked, Tip), git).Actions, Plan(T(DTS.Blocked, Tip), git).Actions);
    }

    public static TheoryData<DTS, string?, string?, WorktreeView, string?> Cases => new()
    {
        { DTS.Integrating, Commit, Tip, WorktreeView.Clean, Tip },
        { DTS.Done, Commit, Tip, WorktreeView.Removing, Tip },
        { DTS.Done, null, Tip, WorktreeView.Clean, Tip },
        { DTS.Done, null, null, WorktreeView.Absent, Tip },
        { DTS.InProgress, null, Tip, WorktreeView.Dirty, null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Plan_AfterApplyingItsActions_PlansNothing_DLV080(DTS status, string? commit, string? tip, WorktreeView worktree, string? reviewed)
    {
        var task = T(status, reviewed);
        var git = new TaskGitView("T1", commit, tip, worktree);
        var plan = Plan(task, git);
        Assert.NotEmpty(plan.Actions);
        foreach (var a in plan.Actions)
        {
            task = a.Next ?? task;
            git = a.Kind switch
            {
                ReconcileKind.Cleanup => git with { BranchTip = null, Worktree = WorktreeView.Absent },
                ReconcileKind.CommitWip => git with { Worktree = WorktreeView.Clean },
                _ => git,
            };
        }

        Assert.Empty(Plan(task, git).Actions);
    }
}
