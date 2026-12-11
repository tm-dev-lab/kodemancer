using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-13 (BLUEPRINT §4.1 "nothing unproven is integrated", gap2/StatesB, DLV-095): a final check that failed or could not run
/// completes the feature without the hand-off. The user's branch (<c>trunk</c>, checked out nowhere) never moves; the same
/// fixture shows that a passed check does move it, so the assertions cannot hold by accident.
/// </summary>
public sealed class HeldHandoffTests : IDisposable
{
    private const string Trunk = "refs/heads/trunk";
    private readonly RunnerFixture _fx = new();
    private readonly string _start;

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    public HeldHandoffTests()
    {
        _fx.Approve("T1");
        _start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, GitRefs.Absent, _start, "test", WorktreeFixture.Identity).IsSuccess);
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = _start }, loaded.Hash).IsSuccess);
    }

    public void Dispose() => _fx.Dispose();

    private static RunnerOptions Mode(AutonomyMode mode) => new() { FinalVerification = true, Mode = mode };

    private string? TrunkTip => GitRefs.Tip(_fx.Main, Trunk).Value;

    private int FinalCalls => _fx.Reviewer.Calls.Count(c => c.Task.Id == FinalVerification.ScratchId);

    private Task<RunReport> Run(RunnerOptions options)
        => _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, Spec);

    /// <summary>M3-37: runs until the fix is proposed and leaves it unconfirmed (<see cref="RunnerFixture.UnconfirmFix"/>).</summary>
    private async Task Propose(RunnerOptions options)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options with { CrashPoint = RunnerFixture.CrashOnceAt(RunnerCrashPoints.AfterFinalFixAutoConfirmed) }));
        _fx.UnconfirmFix();
    }

    private static ReviewSessionResult NotMet(ReviewRequest r) =>
        FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, [])) with { NotMetCriteria = [1] };

    private void FinalAnswers(params Func<ReviewRequest, ReviewSessionResult>[] final)
    {
        var queue = new Queue<Func<ReviewRequest, ReviewSessionResult>>(final);
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId && queue.Count > 0 ? queue.Dequeue()(r) : FakeReviewer.Approve(r);
    }

    private void AssertHeld(RunReport report, string code)
    {
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        var handoff = Assert.IsType<HandoffState>(report.Handoff);
        Assert.Equal(code, handoff.Code);
        Assert.True(handoff.IsHeld);
        Assert.False(handoff.IsDelivered);
        Assert.Equal(_start, TrunkTip); // the base branch did not move
        Assert.Equal(handoff, _fx.State().Handoff);
        Assert.Contains("trunk was not changed", handoff.Detail, StringComparison.Ordinal);
        Assert.Contains(report.Warnings, w => w.Code == code);
    }

    [Fact]
    public async Task Run_FinalCheckPasses_MovesTheBase_Control()
    {
        var report = await Run(Mode(AutonomyMode.Guided));

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, TrunkTip);
    }

    [Theory]
    [InlineData(AutonomyMode.Guided)]
    [InlineData(AutonomyMode.Autonomous)]
    public async Task Run_SecondFailure_HeldWithTheSafeCommand_BaseNotMoved_DLV_095(AutonomyMode mode)
    {
        FinalAnswers(NotMet, NotMet, NotMet);

        var report = await Run(Mode(mode));

        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        AssertHeld(report, HandoffCodes.HeldNotProven);
        var handoff = report.Handoff!;
        Assert.Equal(BaseHandoff.Command("trunk", "kodemancer/S1", fastForward: true), handoff.Command);
        Assert.Equal(Path.TrimEndingDirectorySeparator(_fx.RepoPath), handoff.RunIn);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, handoff.Tip);
        Assert.Equal(2, FinalCalls);
    }

    [Fact]
    public async Task Run_HeldAgain_SameState_NoLoopNoMove()
    {
        FinalAnswers(NotMet, NotMet);
        var first = await Run(Mode(AutonomyMode.Autonomous));
        var executed = _fx.Executor.Calls.Count;

        var again = await Run(Mode(AutonomyMode.Autonomous));

        AssertHeld(again, HandoffCodes.HeldNotProven);
        Assert.Equal(first.Handoff, again.Handoff); // reused for the same tip
        Assert.Equal(executed, _fx.Executor.Calls.Count);
        Assert.Equal(2, FinalCalls);
    }

    [Fact]
    public async Task Run_Declined_Held()
    {
        FinalAnswers(NotMet);
        await Propose(Mode(AutonomyMode.Guided));
        Assert.True(_fx.Runner(Mode(AutonomyMode.Guided)).ConfirmFinalFix(RunnerFixture.Spec, "complete_with_failure").IsSuccess);

        var report = await Run(Mode(AutonomyMode.Guided));

        AssertHeld(report, HandoffCodes.HeldNotProven);
    }

    [Fact]
    public async Task Run_ProofFailsTwice_HeldWithoutReview()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Passed); // T1
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed); // the final rerun
        _fx.ProofFake.Script.Enqueue(ProofStatus.Passed); // the fix task
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed); // the final rerun once more

        var report = await Run(Mode(AutonomyMode.Guided));

        AssertHeld(report, HandoffCodes.HeldNotProven);
        Assert.Equal(0, FinalCalls);
        var final = _fx.State().Final!;
        Assert.Empty(final.Criteria); // never judged: the app shows the goals as not checked
        Assert.Contains(final.Proofs, p => p.ExitCode != 0);
    }

    [Fact]
    public async Task Run_Unavailable_HeldNotChecked_ThenTheNextRunChecksAgainAndDelivers()
    {
        // M3-36: it tries once more by itself first, so both tries fail here.
        FinalAnswers(r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null), r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null));

        var held = await Run(Mode(AutonomyMode.Guided));

        Assert.Equal(RunnerCodes.FinalUnavailable, held.Code);
        AssertHeld(held, HandoffCodes.HeldNotChecked);
        Assert.Contains("until the final check runs again", held.Handoff!.Detail, StringComparison.Ordinal);

        var report = await Run(Mode(AutonomyMode.Guided));

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, TrunkTip);
    }

    [Fact]
    public async Task Run_FinalCheckCouldNotRunOnce_TriesAgainByItselfInTheSameRun_AndDelivers()
    {
        FinalAnswers(r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null));

        var report = await Run(Mode(AutonomyMode.Guided));

        // M3-36: one more try alone, before the feature is held as not checked; the second verdict is the one kept.
        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.FinalRetried);
        Assert.Equal(2, FinalCalls);
        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(FinalVerificationStatus.Passed, _fx.State().Final!.Status);
    }

    [Fact]
    public async Task Run_FinalCheckWithTheLimitReached_NotTriedAgain()
    {
        FinalAnswers(r =>
        {
            Assert.True(SpendLog.Append(_fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, null, "final_verification", "", "m", 1, 1, 5m)).IsSuccess);
            return FakeReviewer.Result(ReviewSessionStatus.Failed, r, null);
        });

        var report = await Run(Mode(AutonomyMode.Guided) with { SpecBudget = new Kodemancer.Core.Agents.RunBudget(MaxUsd: 5m) });

        // The retry reads the spend again: at the person's limit it waits on the limit instead of spending more.
        Assert.Equal((RunEnd.NeedsYou, NeedsYouKind.Budget), (report.End, report.Wait));
        Assert.Equal(1, FinalCalls);
        Assert.Equal(_start, TrunkTip);
    }

    [Fact]
    public async Task Run_WithoutTheFlagAfterAFailure_StillHeld()
    {
        FinalAnswers(NotMet, NotMet);
        await Run(Mode(AutonomyMode.Guided));

        var report = await Run(new RunnerOptions());

        AssertHeld(report, HandoffCodes.HeldNotProven);
    }

    [Fact]
    public async Task HandoffAgain_Held_NeverMovesTheBase()
    {
        FinalAnswers(NotMet, NotMet);
        await Run(Mode(AutonomyMode.Guided));

        var again = _fx.Runner(Mode(AutonomyMode.Guided)).HandoffAgain(RunnerFixture.Spec);

        Assert.True(again.IsSuccess, again.IsSuccess ? null : again.Error.ToString());
        Assert.Equal(HandoffCodes.HeldNotProven, again.Value.Code);
        Assert.Equal(_start, TrunkTip);
    }

    [Fact]
    public async Task Run_OldStateDeliveredBeforeTheRule_StaysDelivered()
    {
        FinalAnswers(NotMet, NotMet);
        await Run(Mode(AutonomyMode.Guided));
        var tip = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, _start, tip, "test", WorktreeFixture.Identity).IsSuccess);
        var current = _fx.Store.Load(RunnerFixture.Spec).Value;
        var delivered = new HandoffState(HandoffCodes.AdvancedCheckout, "trunk advanced", null, DateTimeOffset.UnixEpoch) { Tip = tip };
        Assert.True(_fx.Store.Save(current.State! with { Handoff = delivered }, current.Hash).IsSuccess);

        var report = await Run(Mode(AutonomyMode.Guided));

        Assert.Equal(delivered, report.Handoff); // the work is on trunk: the page says so, truthfully
        Assert.Equal(HandoffCodes.Delivered, HeldHandoff.Run(_fx.Main, RunnerFixture.Spec, "trunk", _start, HandoffCodes.HeldNotProven, DateTimeOffset.UnixEpoch).Code);
    }

    [Fact]
    public void Run_NameThatNeedsQuoting_NoCommand_SaysWhatToDo()
    {
        var held = HeldHandoff.Run(_fx.Main, RunnerFixture.Spec, "feat;x", _start, HandoffCodes.HeldNotProven, DateTimeOffset.UnixEpoch);

        Assert.Equal(HandoffCodes.HeldNotProven, held.Code);
        Assert.Null(held.Command);
        Assert.Null(held.RunIn);
    }

    /// <summary>Review round 2: a recorded name Git refuses is said as such, not as "not recorded".</summary>
    [Fact]
    public void Run_RecordedNameGitRefuses_SaysTheNameIsNotValid()
    {
        var held = HeldHandoff.Run(_fx.Main, RunnerFixture.Spec, "bad..name", _start, HandoffCodes.HeldNotProven, DateTimeOffset.UnixEpoch);

        Assert.Equal(HandoffCodes.HeldNotProven, held.Code);
        Assert.Null(held.Command);
        Assert.Contains("the base branch name recorded at approval is not a valid branch name", held.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("not recorded", held.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeFor_OnlyFailedAndUnavailableHold()
    {
        FinalVerificationState Final(FinalVerificationStatus s) => new(s, "", [], [], DateTimeOffset.UnixEpoch);
        Assert.Null(HeldHandoff.CodeFor(null));
        Assert.Null(HeldHandoff.CodeFor(Final(FinalVerificationStatus.Passed)));
        Assert.Equal(HandoffCodes.HeldNotProven, HeldHandoff.CodeFor(Final(FinalVerificationStatus.Failed)));
        Assert.Equal(HandoffCodes.HeldNotChecked, HeldHandoff.CodeFor(Final(FinalVerificationStatus.Unavailable)));
    }
}
