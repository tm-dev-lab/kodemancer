using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M2-12 on real Git: the reconcile step at the start of every run, the takeover's lock clearing and the sweep.</summary>
public sealed class ReconcileRunTests : IDisposable
{
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private readonly RunnerFixture _fx = new();

    public ReconcileRunTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private Task<RunReport> Run(RunnerOptions? options = null, Action<string>? integrationCrash = null) =>
        _fx.Runner(options, integrationCrash).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);

    private static Action<string> CrashOnceAt(string point)
    {
        var crashed = false;
        return p =>
        {
            if (p == point && !crashed)
            {
                crashed = true;
                throw new InvalidOperationException("killed at " + p);
            }
        };
    }

    private static string TaskBranch => "refs/heads/" + WorktreeLayout.TaskBranch(RunnerFixture.Spec, "T1");

    /// <summary>A run killed after the ref advance, then the state edited to BLOCKED: commit on base, worktree and branch left.</summary>
    private async Task IntegratedButBlockedOnDisk()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(integrationCrash: CrashOnceAt(IntegrationCrashPoints.AfterRefAdvanced)));
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        _fx.SetState(_fx.TaskState("T1") with { Status = DeliveryTaskStatus.Blocked, Block = new BlockInfo("x", BlockClass.Quality, "x") });
    }

    /// <summary>A lock left by a process that is gone (a PID no process can have), so the next acquire is a takeover.</summary>
    private void DeadRunLock() => _ = RunLock.Acquire(_fx.Paths.LockFile(RunnerFixture.Spec), new DeadProbe()).Value;

    [Fact]
    public async Task Run_CommitOnBaseWhileBlocked_MarksDoneAndRemovesWorktreeAndBranch()
    {
        await IntegratedButBlockedOnDisk();

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T1").Status);
        Assert.False(_fx.WorktreeExists("T1"));
        Assert.Null(GitRefs.Tip(_fx.Main, TaskBranch).Value);
        Assert.Single(_fx.Reviewer.Calls);
    }

    [Fact]
    public async Task Run_DoneWithAHalfPrunedWorktree_CompletesWithNoTaskBranchLeft_M329()
    {
        await IntegratedButBlockedOnDisk();
        _fx.SetState(_fx.TaskState("T1") with { Status = DeliveryTaskStatus.Done, Block = null });
        var path = _fx.Layout.TaskPath(RunnerFixture.Spec, "T1");
        File.WriteAllText(WorktreeLayout.RemovalMarker(path), ""); // killed inside Remove's prune
        File.Delete(Path.Combine(_fx.Main.GitDir, "worktrees", WorktreeLayout.AdminName(RunnerFixture.Spec, "T1"), "commondir"));

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.False(_fx.WorktreeExists("T1"));
        Assert.False(Directory.Exists(Path.Combine(_fx.Main.GitDir, "worktrees", WorktreeLayout.AdminName(RunnerFixture.Spec, "T1"))));
        Assert.Null(GitRefs.Tip(_fx.Main, TaskBranch).Value);
    }

    [Fact]
    public async Task Run_MarkedButIntactWorktreeEditedAfterwards_KeepsTheEditAndBranch_DLV025()
    {
        await IntegratedButBlockedOnDisk();
        var path = _fx.Layout.TaskPath(RunnerFixture.Spec, "T1");
        File.WriteAllText(WorktreeLayout.RemovalMarker(path), ""); // a removal stopped with the worktree whole (a lock, a kill)
        var edit = Path.Combine(path, "human.txt");
        File.WriteAllText(edit, "mine\n");

        var first = await Run();
        var second = await Run();

        Assert.Equal("mine\n", File.ReadAllText(edit));
        Assert.NotNull(GitRefs.Tip(_fx.Main, TaskBranch).Value);
        Assert.Contains(second.Warnings, w => w.Code == ReconcileCodes.WorktreeKept);
        Assert.Equal(RunEnd.Completed, first.End);
    }

    [Fact]
    public async Task Run_MarkedWorktreeSwitchedOffItsBranchWithAnEdit_KeepsTheFolderAndTheEdit_DLV025()
    {
        await IntegratedButBlockedOnDisk();
        var path = _fx.Layout.TaskPath(RunnerFixture.Spec, "T1");
        File.WriteAllText(WorktreeLayout.RemovalMarker(path), ""); // a removal stopped with the worktree whole
        var admin = Path.Combine(_fx.Main.GitDir, "worktrees", WorktreeLayout.AdminName(RunnerFixture.Spec, "T1"));
        _fx.Main.Repo.Refs.Add("refs/heads/mine", GitRefs.Tip(_fx.Main, TaskBranch).Value!); // git switch -c mine
        File.WriteAllText(Path.Combine(admin, "HEAD"), "ref: refs/heads/mine\n");
        var edit = Path.Combine(path, "human.txt");
        File.WriteAllText(edit, "mine\n");

        var first = await Run();
        var second = await Run();

        Assert.Equal((RunEnd.Completed, RunEnd.Completed), (first.End, second.End));
        Assert.Equal("mine\n", File.ReadAllText(edit));
        Assert.True(Directory.Exists(admin));
        Assert.NotNull(GitRefs.Tip(_fx.Main, "refs/heads/mine").Value);
    }

    [Fact]
    public async Task Run_DoneTaskBranchAtReviewedShaWithNoRegisteredWorktree_IsDroppedAtTheEnd_M329()
    {
        await IntegratedButBlockedOnDisk();
        _fx.SetState(_fx.TaskState("T1") with { Status = DeliveryTaskStatus.Done, Block = null });
        // Git no longer registers the folder: reconcile keeps it (never proven clean) and plans no cleanup for the branch.
        Directory.Delete(Path.Combine(_fx.Main.GitDir, "worktrees", WorktreeLayout.AdminName(RunnerFixture.Spec, "T1")), recursive: true);
        Assert.Equal(_fx.TaskState("T1").ReviewedSha, GitRefs.Tip(_fx.Main, TaskBranch).Value);

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Null(GitRefs.Tip(_fx.Main, TaskBranch).Value);
        Assert.True(_fx.WorktreeExists("T1"));
        Assert.Contains(report.Warnings, w => w.Code == ReconcileCodes.WorktreeKept);
    }

    [Fact]
    public async Task Run_DoneOnDiskWithoutCommitAndTipReviewed_ReintegratesWithoutANewReview_DLV001()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(new RunnerOptions { CrashPoint = CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) }));
        _fx.SetState(_fx.TaskState("T1") with { Status = DeliveryTaskStatus.Done });

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.Single(_fx.Reviewer.Calls);
        Assert.Equal(1, _fx.IntegrationProofRuns); // no evidence survives the run: the proof reran on the candidate
    }

    [Fact]
    public async Task Run_IntegratedWithDirtyWorktree_DoneAndKeptAndFlaggedEveryRun()
    {
        await IntegratedButBlockedOnDisk();
        var junk = Path.Combine(_fx.Layout.TaskPath(RunnerFixture.Spec, "T1"), "human.txt");
        File.WriteAllText(junk, "mine\n");

        var first = await Run();
        var second = await Run();

        // M2-10/DLV-025: DONE comes from Git; the folder with someone's changes is never cleaned, only reported.
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T1").Status);
        Assert.True(File.Exists(junk));
        Assert.NotNull(GitRefs.Tip(_fx.Main, TaskBranch).Value);
        Assert.Contains(first.Warnings, w => w.Code == ReconcileCodes.WorktreeKept);
        Assert.Contains(second.Warnings, w => w.Code == ReconcileCodes.WorktreeKept);
    }

    [Fact]
    public async Task Run_HumanCommitsInAKeptWorktree_BranchSurvives_RCN01()
    {
        await IntegratedButBlockedOnDisk();
        var worktree = _fx.Layout.TaskPath(RunnerFixture.Spec, "T1");
        File.WriteAllText(Path.Combine(worktree, "human.txt"), "mine\n");
        Assert.Contains((await Run()).Warnings, w => w.Code == ReconcileCodes.WorktreeKept);
        var human = GitCommit.CommitLeftovers(worktree, TaskBranch, "human work", WorktreeFixture.Identity, DateTimeOffset.UnixEpoch).Value;

        var report = await Run();

        Assert.Equal(human, GitRefs.Tip(_fx.Main, TaskBranch).Value);
        Assert.True(_fx.WorktreeExists("T1"));
        Assert.Contains(report.Warnings, w => w.Code == ReconcileCodes.BranchKept);
    }

    [Fact]
    public async Task Run_KilledRightAfterTheAttemptStarted_NoBranchMissingFlag()
    {
        var options = new RunnerOptions { CrashPoint = CrashOnceAt(RunnerCrashPoints.AfterAttemptStarted) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));

        var report = await Run(options);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.DoesNotContain(report.Warnings, w => w.Code == ReconcileCodes.BranchMissing);
    }

    [Fact]
    public async Task Run_OtherSpecLockDead_SweepsAndLeavesThatLockAlone()
    {
        var otherLock = _fx.Paths.LockFile("S2");
        _ = RunLock.Acquire(otherLock, new DeadProbe()).Value;
        var before = File.ReadAllBytes(otherLock);
        var orphan = _fx.Layout.TaskPath("S9", "T1");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(orphan + WorktreeLayout.MarkerSuffix, "");

        Assert.Equal(RunEnd.Completed, (await Run()).End);

        Assert.False(Directory.Exists(orphan));
        Assert.Equal(before, File.ReadAllBytes(otherLock)); // IsLive only reads; it never takes another spec's lock over
    }

    [Fact]
    public async Task Run_KilledMidSession_CommitsWipAndTheNextSessionGetsProgress_RPL022()
    {
        _fx.Executor.Script.Enqueue(r =>
        {
            File.WriteAllText(Path.Combine(r.Worktree.Path, "half.txt"), "half\n");
            throw new InvalidOperationException("killed mid-session");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run());
        GitError? wipDirt = new(GitCodes.InvalidArgument, "not reached");
        _fx.Executor.Script.Enqueue(r =>
        {
            wipDirt = TaskWorktrees.Dirt(r.Worktree.Path);
            return _fx.Executor.Work(r);
        });

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(Reconciler.KilledSessionProgress, _fx.Executor.Calls[^1].Request.Brief.Progress);
        Assert.Single(_fx.TaskState("T1").AttemptLog);
        Assert.Null(wipDirt); // the leftovers were committed before the new session started
    }

    [Fact]
    public async Task Run_KilledInsideTheWorktreeCheckout_RebuildsItAndCommitsNoWip_M214()
    {
        _fx.Executor.Script.Enqueue(r =>
        {
            // As a kill inside Add's checkout leaves it: the create marker, and files not checked out yet.
            File.Delete(Path.Combine(r.Worktree.Path, "a.txt"));
            File.WriteAllText(WorktreeLayout.RemovalMarker(r.Worktree.Path), "");
            throw new InvalidOperationException("killed in the checkout");
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run());

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        using var repo = new LibGit2Sharp.Repository(_fx.RepoPath);
        Assert.NotNull(repo.Branches[WorktreeLayout.IntegrationBranch(RunnerFixture.Spec)].Tip["a.txt"]); // never committed as deleted
    }

    [Fact]
    public async Task Run_ReviewerStopsOnBudget_ParksBudgetAndContinueReviewsAgain()
    {
        _fx.Reviewer.Script.Enqueue(r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null) with
        {
            Errors = [new DeliveryError(ReviewCodes.ReviewBudget, "the review ended without a verdict (budget)")],
        });

        var report = await Run();

        Assert.Equal((RunEnd.NeedsYou, RunnerCodes.TaskBudget), (report.End, report.Code));
        var parked = _fx.TaskState("T1");
        Assert.Equal((DeliveryTaskStatus.NeedsYou, DeliveryTaskStatus.InReview, 0, 0), (parked.Status, parked.ResumeStatus, parked.Attempts, parked.ReviewRetries));
        Assert.Equal(NeedsYouKind.Budget, Assert.Single(parked.NeedsYou).Kind);
        Assert.True(_fx.Runner().Unblock(RunnerFixture.Spec, T1, "continue", null).IsSuccess);
        Assert.Equal(RunEnd.Completed, (await Run()).End);
        Assert.Equal(2, _fx.Reviewer.Calls.Count);
        Assert.Single(_fx.Executor.Calls);
    }

    [Fact]
    public async Task Run_AfterTakeover_ClearsTheDeadRunsGitLocks()
    {
        DeadRunLock();
        var refLock = Path.Combine(_fx.Main.GitDir, "refs", "heads", "kodemancer", RunnerFixture.Spec + ".lock");
        File.WriteAllText(refLock, "");

        var report = await Run();

        // Without the clearing the integration's ref advance would fail on the held lock.
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.False(File.Exists(refLock));
        Assert.Contains(report.Warnings, w => w.Code == ReconcileCodes.StaleLocksCleared);
    }

    [Fact]
    public async Task Run_WithoutTakeover_LeavesGitLocksAlone()
    {
        var refLock = Path.Combine(_fx.Main.GitDir, "refs", "heads", "kodemancer", RunnerFixture.Spec + ".lock");
        File.WriteAllText(refLock, "");

        var report = await Run();

        Assert.NotEqual(RunEnd.Completed, report.End);
        Assert.True(File.Exists(refLock));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_MarkedOrphan_SweptOnlyWhenNoOtherSpecRunLives(bool otherRunLive)
    {
        var orphan = _fx.Layout.TaskPath("S9", "T1");
        Directory.CreateDirectory(orphan);
        File.WriteAllText(orphan + WorktreeLayout.MarkerSuffix, "");
        using var other = otherRunLive ? RunLock.Acquire(_fx.Paths.LockFile("S2"), new SystemProcessProbe()).Value : null;

        Assert.Equal(RunEnd.Completed, (await Run()).End);

        Assert.Equal(otherRunLive, Directory.Exists(orphan));
    }

    [Fact]
    public async Task Run_UnmarkedOrphan_KeptAndReported()
    {
        var orphan = _fx.Layout.TaskPath("S9", "T1");
        Directory.CreateDirectory(orphan);

        var report = await Run();

        Assert.True(Directory.Exists(orphan));
        Assert.Contains(report.Warnings, w => w.Code == ReconcileCodes.OrphanKept && w.Detail.EndsWith("T1", StringComparison.Ordinal));
    }

    public static TheoryData<string> Points => [.. ReconcileCrashPoints.All];

    [Theory]
    [MemberData(nameof(Points))]
    public async Task Run_KilledAtReconcileCrashPoint_NextRunEndsTheSame(string point)
    {
        await IntegratedButBlockedOnDisk();
        DeadRunLock();
        var options = new RunnerOptions { CrashPoint = CrashOnceAt(point) };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));
        var report = await Run(options);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T1").Status);
        Assert.False(_fx.WorktreeExists("T1"));
        var parts = new RunnerParts(_fx.Main, _fx.Layout, WorktreeFixture.Identity, _fx.Executor, _fx.ProofFake, _fx.Reviewer, null!, new RunnerOptions(),
            _fx.Paths, _fx.Store, new Kodemancer.Core.Delivery.Events.EventGuard(null));
        var view = ReconcileStep.Read(parts, RunnerFixture.Spec, ["T1"]).Value;
        Assert.Empty(Reconciler.Plan(_fx.State().Tasks, new Dictionary<string, TaskTier>(), view).Actions); // DLV-080
    }

    private sealed class DeadProbe : IProcessProbe
    {
        public int CurrentPid => int.MaxValue - 1;

        public DateTimeOffset? StartTimeOf(int pid) => DateTimeOffset.UnixEpoch;
    }
}
