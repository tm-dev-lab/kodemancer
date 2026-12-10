using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using F = Kodemancer.Core.Tests.Delivery.Integration.IntegrationFixture;

namespace Kodemancer.Core.Tests.Delivery.Integration;

public sealed class IntegrationServiceTests : IDisposable
{
    private readonly F _fx = new();

    public void Dispose() => _fx.Dispose();

    private Task<Kodemancer.Core.Models.Result<IntegrationDone, IntegrationError>> Integrate(IntegrationRequest? request = null,
        Action<string>? crash = null, CancellationToken ct = default) =>
        _fx.Service(crash).IntegrateAsync(request ?? _fx.Request(), ct);

    [Fact]
    public async Task Integrate_TreeEqualsTested_ReusesEvidenceCommitsWithReceiptAndCleansUp_DLV062_DLV063()
    {
        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        Assert.True(r.Value.EvidenceReused);
        Assert.False(r.Value.Resumed);
        Assert.Empty(r.Value.Warnings);
        Assert.Empty(_fx.ProofCalls);
        Assert.Equal(r.Value.CommitSha, _fx.Tip(F.BaseRef));
        var commit = Assert.Single(_fx.IntegrationCommits());
        Assert.Equal("feat(S1): T1 - Add the feature", commit.Message);
        Assert.Equal([_fx.BaseSha], commit.Parents);
        Assert.Equal("feature\n", _fx.FileAt(commit.Sha, "feature.txt"));
        Assert.Equal($"reused=True;tested={_fx.TaskTip}", _fx.FileAt(commit.Sha, F.ReceiptPath));
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState().Status);
        Assert.False(Directory.Exists(_fx.Worktree.Path));
        Assert.False(_fx.RefExists(F.TaskRef));
    }

    [Fact]
    public async Task Integrate_BaseMovedSinceReview_RerunsProofInScratchWorktreeOfCandidate_Q15()
    {
        var moved = _fx.MoveBase();

        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        Assert.False(r.Value.EvidenceReused);
        var call = Assert.Single(_fx.ProofCalls);
        Assert.Equal(_fx.ScratchPath, call.Worktree);
        Assert.Contains("other.txt", call.Files);
        Assert.Contains("feature.txt", call.Files);
        Assert.Equal(call.Sha, r.Value.BaseEvidence!.TestedSha);
        var commit = Assert.Single(_fx.IntegrationCommits());
        Assert.Equal([moved], commit.Parents);
        Assert.Equal($"reused=False;tested={call.Sha}", _fx.FileAt(commit.Sha, F.ReceiptPath));
        Assert.False(Directory.Exists(_fx.ScratchPath));
        Assert.False(_fx.RefExists("refs/heads/" + WorktreeLayout.TaskBranch(F.Spec, IntegrationService.ScratchId(F.TaskId))));
    }

    [Fact]
    public async Task Integrate_ProofLeavesBuildOutputInScratch_ScratchRemovedWithoutWarning()
    {
        _fx.MoveBase();
        _fx.DuringProof = () => File.WriteAllText(Path.Combine(_fx.ScratchPath, "bin.out"), "build output");

        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Empty(r.Value.Warnings);
        Assert.False(Directory.Exists(_fx.ScratchPath));
        Assert.False(_fx.RefExists(F.ScratchRef));
    }

    [Fact]
    public async Task Integrate_StaleScratchFromKilledProof_RebuiltOnTheCandidate()
    {
        _fx.LeaveStaleScratch(_fx.BaseSha);
        _fx.MoveBase();

        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        var call = Assert.Single(_fx.ProofCalls);
        Assert.Contains("other.txt", call.Files);
        Assert.Contains("feature.txt", call.Files);
        Assert.Equal(call.Sha, r.Value.BaseEvidence!.TestedSha);
        Assert.False(Directory.Exists(_fx.ScratchPath));
    }

    [Fact]
    public async Task Integrate_TaskBranchMissing_RefusedWithoutStateChange()
    {
        Assert.True(TaskWorktrees.Remove(_fx.Main, _fx.Layout, F.Spec, F.TaskId).IsSuccess);

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.BranchMissing, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Approved, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_WorktreeUnregisteredAfterAdvance_DoneWithUnverifiedWarning_DLV027()
    {
        var r = await Integrate(crash: point =>
        {
            if (point == IntegrationCrashPoints.AfterRefAdvanced)
                Directory.Delete(_fx.AdminDir, recursive: true);
        });

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(WorktreeCodes.Unverified, Assert.Single(r.Value.Warnings).Code);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_NoTestedEvidence_RerunsEvenWithEqualTree_DLV062()
    {
        var r = await Integrate(_fx.Request(noEvidence: true));

        Assert.True(r.IsSuccess, r.ToString());
        Assert.False(r.Value.EvidenceReused);
        Assert.Single(_fx.ProofCalls);
    }

    [Fact]
    public async Task Integrate_EvidenceOfAnotherProofList_Reruns_DLV031()
    {
        var other = F.Evidence(_fx.TaskTip, ProofStatus.Passed).Value with { ProofHash = ProofRunner.HashProof(["other"]) };

        var r = await Integrate(_fx.Request(other));

        Assert.False(r.Value.EvidenceReused);
        Assert.Single(_fx.ProofCalls);
    }

    [Fact]
    public async Task Integrate_BaseProofFails_DiscardsCandidateAndBlocksQuality_Q15()
    {
        var moved = _fx.MoveBase();
        _fx.ProofResult = sha => F.Evidence(sha, ProofStatus.Failed);

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.BaseTestsFailed, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Blocked, r.Error.StatusAfter);
        Assert.Equal(ProofStatus.Failed, r.Error.Evidence!.Status);
        Assert.Equal(moved, _fx.Tip(F.BaseRef));
        Assert.Empty(_fx.IntegrationCommits());
        var state = _fx.TaskState();
        Assert.Equal(DeliveryTaskStatus.Blocked, state.Status);
        Assert.Equal(new BlockInfo(IntegrationCodes.BaseTestsFailed, BlockClass.Quality, state.Block!.Detail), state.Block);
        Assert.False(Directory.Exists(_fx.ScratchPath));
        Assert.False(_fx.RefExists(F.ScratchRef)); // the candidate is unreferenced again
        Assert.True(Directory.Exists(_fx.Worktree.Path)); // the task's work is kept
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Integrate_BaseProofCannotRun_BlocksEnvironmental_DLV065(bool runnerError)
    {
        _fx.MoveBase();
        _fx.ProofResult = sha => runnerError
            ? new DeliveryError(ProofCodes.InvalidWorktree, "gone")
            : F.Evidence(sha, ProofStatus.MissingProgram);

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.BaseTestsNotRun, r.Error.Code);
        Assert.Equal(BlockClass.Environmental, _fx.TaskState().Block!.Class);
        Assert.Empty(_fx.IntegrationCommits());
    }

    [Fact]
    public async Task Integrate_SquashConflicts_BlocksWithoutTouchingBase()
    {
        var moved = _fx.MoveBase("feature.txt", "base version\n");

        var r = await Integrate();

        Assert.Equal(GitCodes.Conflict, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Blocked, _fx.TaskState().Status);
        Assert.Equal(moved, _fx.Tip(F.BaseRef));
        Assert.Empty(_fx.ProofCalls);
    }

    [Fact]
    public async Task Integrate_ReviewedShaIsNotTip_ReturnsToInReview_DLV066()
    {
        _fx.SetTask(_fx.TaskState() with { ReviewedSha = _fx.BaseSha });

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.ReviewedShaMismatch, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.InReview, r.Error.StatusAfter);
        Assert.Equal(DeliveryTaskStatus.InReview, _fx.TaskState().Status);
        Assert.Equal(_fx.BaseSha, _fx.Tip(F.BaseRef));
    }

    [Theory]
    [InlineData(DeliveryTaskStatus.InReview)]
    [InlineData(DeliveryTaskStatus.Blocked)]
    [InlineData(DeliveryTaskStatus.Done)]
    public async Task Integrate_StatusNotApproved_RefusedWithoutChange_DLV066(DeliveryTaskStatus status)
    {
        _fx.SetTask(_fx.TaskState() with { Status = status });

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.NotApproved, r.Error.Code);
        Assert.Equal(status, _fx.TaskState().Status);
        Assert.Equal(_fx.BaseSha, _fx.Tip(F.BaseRef));
    }

    [Fact]
    public async Task Integrate_DirtyWorktree_RefusedWithoutStateChange_DLV025()
    {
        File.WriteAllText(Path.Combine(_fx.Worktree.Path, "notes.txt"), "uncommitted");

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.FinalizeDirty, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Approved, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_BaseBranchMissing_FailsClosed_DLV082()
    {
        using (var repo = new LibGit2Sharp.Repository(_fx.Main.WorkingDirectory))
            repo.Refs.Remove(F.BaseRef);

        var r = await Integrate();

        Assert.Equal(IntegrationCodes.BaseMissing, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Approved, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_UnknownTask_TaskNotFound()
    {
        var r = await Integrate(_fx.Request() with { TaskId = "T9" });

        Assert.Equal(IntegrationCodes.TaskNotFound, r.Error.Code);
    }

    [Theory]
    [InlineData("Two\nlines", F.ReceiptPath)]
    [InlineData("Title", ".kodemancer/state/r.json")]
    [InlineData("Title", "receipts/T1.json")]
    [InlineData("Title", ".kodemancer/")]
    public async Task Integrate_BadTitleOrReceiptPath_InvalidRequest(string title, string receiptPath)
    {
        var r = await Integrate(_fx.Request() with { Title = title, ReceiptPath = receiptPath });

        Assert.Equal(IntegrationCodes.InvalidRequest, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Approved, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_CancelledBeforeStart_NothingPersisted_DLV068()
    {
        var r = await Integrate(ct: new CancellationToken(canceled: true));

        Assert.Equal(IntegrationCodes.Cancelled, r.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Approved, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_CancelledDuringBaseProof_StillFinishes_DLV068()
    {
        _fx.MoveBase();
        using var cts = new CancellationTokenSource();
        _fx.DuringProof = cts.Cancel;

        var r = await Integrate(ct: cts.Token);

        Assert.True(r.IsSuccess, r.ToString());
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState().Status);
    }

    [Fact]
    public async Task Integrate_BaseMovesDuringProof_BaseMovedStaysIntegratingThenRetrySucceeds()
    {
        string? interloper = null;
        _fx.MoveBase();
        _fx.DuringProof = () => interloper ??= _fx.MoveBase("third.txt", "3\n");

        var first = await Integrate();

        Assert.Equal(GitCodes.BaseMoved, first.Error.Code);
        Assert.Equal(DeliveryTaskStatus.Integrating, first.Error.StatusAfter);
        Assert.Equal(interloper, _fx.Tip(F.BaseRef)); // never forced
        Assert.Equal(DeliveryTaskStatus.Integrating, _fx.TaskState().Status);

        var second = await Integrate();

        Assert.True(second.IsSuccess, second.ToString());
        var commit = Assert.Single(_fx.IntegrationCommits());
        Assert.Equal([interloper!], commit.Parents);
    }

    [Fact]
    public async Task Integrate_CleanupFailsAfterAdvance_DoneWithWarning_DLV027()
    {
        var r = await Integrate(crash: point =>
        {
            if (point == IntegrationCrashPoints.AfterRefAdvanced)
                File.WriteAllText(Path.Combine(_fx.Worktree.Path, "late.txt"), "written after the advance");
        });

        Assert.True(r.IsSuccess, r.ToString());
        var warning = Assert.Single(r.Value.Warnings);
        Assert.Equal(WorktreeCodes.Dirty, warning.Code);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState().Status);
        Assert.True(Directory.Exists(_fx.Worktree.Path));
    }

    public static TheoryData<string> CrashPoints() => new(IntegrationCrashPoints.All);

    [Theory]
    [MemberData(nameof(CrashPoints))]
    public async Task Integrate_KilledAtCrashPoint_ResumeEndsDoneWithOneCommit_DLV004_DLV067(string point)
    {
        _fx.MoveBase(); // the base proof runs, so every crash point is reached
        var killed = false;

        await Assert.ThrowsAsync<SimulatedKill>(() => Integrate(crash: p =>
        {
            if (p == point && !killed)
            {
                killed = true;
                throw new SimulatedKill();
            }
        }));
        Assert.Equal(point == IntegrationCrashPoints.AfterDonePersisted ? DeliveryTaskStatus.Done : DeliveryTaskStatus.Integrating,
            _fx.TaskState().Status);

        var r = await Integrate();

        Assert.True(r.IsSuccess, r.ToString());
        var advanced = point is IntegrationCrashPoints.AfterRefAdvanced or IntegrationCrashPoints.AfterDonePersisted;
        Assert.Equal(advanced, r.Value.Resumed);
        var commit = Assert.Single(_fx.IntegrationCommits());
        Assert.Equal(commit.Sha, r.Value.CommitSha);
        Assert.Equal(commit.Sha, _fx.Tip(F.BaseRef));
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState().Status);
        Assert.False(Directory.Exists(_fx.Worktree.Path));
        Assert.False(Directory.Exists(_fx.ScratchPath));
    }

    [Fact]
    public async Task Integrate_AlreadyDone_IsIdempotent()
    {
        var first = await Integrate();

        var again = await Integrate();

        Assert.True(again.IsSuccess, again.ToString());
        Assert.True(again.Value.Resumed);
        Assert.Equal(first.Value.CommitSha, again.Value.CommitSha);
        Assert.Single(_fx.IntegrationCommits());
    }

    private sealed class SimulatedKill : Exception;
}
