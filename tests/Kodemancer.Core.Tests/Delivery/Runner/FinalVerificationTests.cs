using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M2-18 (O5, DLV-095, RPL-045): final verification after every task is DONE, behind a flag.</summary>
public sealed class FinalVerificationTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    // M2-30: only Supervised still waits for the human on a proposed fix, so the human-path tests run in it.
    private static readonly RunnerOptions On = new() { FinalVerification = true, Mode = AutonomyMode.Supervised };
    private static readonly RunnerOptions Guided = new() { FinalVerification = true };

    public FinalVerificationTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    /// <summary>Runs once; in Supervised, each task's acceptance wait is answered and the run goes on.</summary>
    private async Task<RunReport> Run(RunnerOptions? options = null)
    {
        var o = options ?? On;
        while (true)
        {
            var report = await _fx.Runner(o).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, Spec);
            if (report.Code != RunnerCodes.Acceptance || report.TaskId is not { } id)
                return report;
            Assert.True(_fx.Runner(o).Unblock(RunnerFixture.Spec, id == T1.Id ? T1 : _fx.State().Final!.Fix!.ToDocument(), "accept", null).IsSuccess);
        }
    }

    private List<ReviewRequest> FinalCalls => _fx.Reviewer.Calls.Where(c => c.Task.Id == FinalVerification.ScratchId).ToList();

    private static ReviewSessionResult NotMet(ReviewRequest r) =>
        FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, [])) with { NotMetCriteria = [1] };

    /// <summary>Task reviews approve; the final reviews follow <paramref name="final"/> in order.</summary>
    private void FinalAnswers(params Func<ReviewRequest, ReviewSessionResult>[] final)
    {
        var queue = new Queue<Func<ReviewRequest, ReviewSessionResult>>(final);
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId && queue.Count > 0 ? queue.Dequeue()(r) : FakeReviewer.Approve(r);
    }

    [Fact]
    public async Task Run_FlagOff_NoFinalVerification()
    {
        var report = await Run(new RunnerOptions());

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.Completed, report.Code);
        Assert.Empty(FinalCalls);
        Assert.Null(_fx.State().Final);
    }

    [Fact]
    public async Task Run_GlobalCriteriaMet_CompletesPassedAndRemovesScratch()
    {
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        var call = Assert.Single(FinalCalls);
        Assert.Equal(["It works end to end"], call.Task.Criteria);
        Assert.Equal(_fx.Main.Repo.Refs[RunnerFixture.BaseRef].TargetIdentifier, call.Evidence.TestedSha); // proof on the integration tip
        Assert.Equal(FinalVerificationStatus.Passed, _fx.State().Final!.Status);
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.False(_fx.WorktreeExists(FinalVerification.ScratchId));
        Assert.Contains("\"role\":\"final_verification\"", File.ReadAllText(_fx.SpendFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_CriterionNotMet_ProposesOneFixTaskAndWaits()
    {
        FinalAnswers(NotMet);

        var report = await Run();

        Assert.Equal(RunEnd.NeedsYou, report.End);
        Assert.Equal(RunnerCodes.FinalFixProposed, report.Code);
        var final = _fx.State().Final!;
        Assert.Equal(FinalVerificationStatus.FixProposed, final.Status);
        Assert.Equal("T2", final.Fix!.Id);
        Assert.Equal(["G1: It works end to end"], final.Fix.Criteria);
        Assert.Equal(["T1"], final.Fix.DependsOn);
        Assert.NotEqual(SpecStatus.Completed, _fx.State().Status);
        Assert.False(_fx.WorktreeExists(FinalVerification.ScratchId));

        var again = await Run(); // waits for the human; no second verification
        Assert.Equal(RunnerCodes.FinalFixProposed, again.Code);
        Assert.Single(FinalCalls);
    }

    [Fact]
    public async Task Run_ConfirmedFixFailsAgain_CompletesHeldWithFailureReportedNoLoop()
    {
        FinalAnswers(NotMet, NotMet);
        await Run();

        var confirmed = _fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "confirm_final_fix");
        Assert.True(confirmed.IsSuccess, confirmed.ToString());
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.FinalFailed);
        Assert.Contains("G1", report.Detail, StringComparison.Ordinal);
        Assert.Contains(_fx.Executor.Calls, c => c.Request.Brief.Task.Id == "T2");
        Assert.NotNull(_fx.IntegrationCommit("T2"));
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code); // M3-13: completed, never handed off

        var executed = _fx.Executor.Calls.Count;
        var rerun = await Run();
        Assert.Equal(RunnerCodes.FinalFailed, rerun.Code);
        Assert.Equal(HandoffCodes.HeldNotProven, rerun.Handoff?.Code);
        Assert.Equal(2, FinalCalls.Count);
        Assert.Equal(executed, _fx.Executor.Calls.Count);
    }

    [Fact]
    public async Task Run_ConfirmedFixPasses_CompletesPassed()
    {
        FinalAnswers(NotMet);
        await Run();
        _fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "confirm_final_fix");

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T2").Status);
    }

    [Fact]
    public async Task ConfirmFinalFix_Declined_CompletesHeldWithoutRunningFix()
    {
        FinalAnswers(NotMet);
        await Run();

        Assert.True(_fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "complete_with_failure").IsSuccess);
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code);
        Assert.DoesNotContain(_fx.Executor.Calls, c => c.Request.Brief.Task.Id == "T2");
    }

    [Fact]
    public async Task ConfirmFinalFix_NothingProposedOrUnknownOption_Refused()
    {
        Assert.Equal(RunnerCodes.NotWaiting, _fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "confirm_final_fix").Error.Code);
        FinalAnswers(NotMet);
        await Run();
        Assert.Equal(RunnerCodes.UnknownOption, _fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "skip").Error.Code);
    }

    [Fact]
    public async Task Run_ProofFailsOnTip_ProposesFixWithoutReview()
    {
        _fx.ProofFake.Script.Enqueue(ProofStatus.Passed); // the task's own proof
        _fx.ProofFake.Script.Enqueue(ProofStatus.Failed); // the final rerun

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalFixProposed, report.Code);
        Assert.Empty(FinalCalls);
        Assert.Contains("dotnet test", Assert.Single(_fx.State().Final!.Fix!.Criteria), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ReviewerUnavailable_CompletesHeldWithNotice()
    {
        // M3-36: it tries once more by itself first, so both tries fail here.
        FinalAnswers(r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null), r => FakeReviewer.Result(ReviewSessionStatus.Failed, r, null));

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.FinalUnavailable, report.Code);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.FinalUnavailable);
        Assert.Equal(FinalVerificationStatus.Unavailable, _fx.State().Final!.Status);
        Assert.Equal(HandoffCodes.HeldNotChecked, report.Handoff?.Code);
    }

    [Fact]
    public async Task Run_UnverifiedOnly_PassesWithPending()
    {
        FinalAnswers(FakeReviewer.Unverified);

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        Assert.Equal(["G1: It works end to end"], _fx.State().Final!.Pending);
    }

    [Fact]
    public async Task Run_CancelledDuringFinalProof_NotSavedAndVerifiesAgain()
    {
        using var cts = new CancellationTokenSource();
        _fx.ProofFake.During = path => { if (path.Contains(FinalVerification.ScratchId, StringComparison.Ordinal)) cts.Cancel(); };

        var report = await _fx.Runner(Guided).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], cts.Token, Spec);

        Assert.Equal(RunEnd.Cancelled, report.End);
        Assert.Null(_fx.State().Final);
        Assert.NotEqual(SpecStatus.Completed, _fx.State().Status);
        Assert.Empty(FinalCalls);
        _fx.ProofFake.During = null;
        Assert.True((await Run()).Code == RunnerCodes.FinalPassed);
    }

    [Fact]
    public async Task Run_CancelledDuringFinalReview_NotSaved()
    {
        using var cts = new CancellationTokenSource();
        FinalAnswers(r =>
        {
            cts.Cancel();
            return FakeReviewer.Result(ReviewSessionStatus.Failed, r, null);
        });

        var report = await _fx.Runner(Guided).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], cts.Token, Spec);

        Assert.Equal(RunEnd.Cancelled, report.End);
        Assert.Equal(RunnerCodes.Cancelled, report.Code);
        Assert.Null(_fx.State().Final);
        Assert.NotEqual(SpecStatus.Completed, _fx.State().Status);
    }

    [Fact]
    public async Task Run_ChangesRequestedLowOnlyNoCriteriaJudged_FailsWithUnjudgedCriteria()
    {
        FinalAnswers(r => FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, [])));

        var report = await Run();

        Assert.Equal(RunnerCodes.FinalFixProposed, report.Code);
        Assert.Equal(["G1: It works end to end"], _fx.State().Final!.Unmet);
    }

    [Fact]
    public async Task Run_SecretInUnmetText_StoredAndReportedRedacted()
    {
        var secret = "sk-" + "test0123456789abcdefghijklmnop";
        var spec = Spec with { GlobalCriteria = [new GlobalCriterion("G1", "Uses key " + secret)] };
        FinalAnswers(NotMet, NotMet);
        // Guided confirms the fix itself (M2-30): fail, fix, fail again in one run.
        var report = await _fx.Runner(Guided).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, spec);

        var final = _fx.State().Final!;
        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        Assert.DoesNotContain(secret, report.Detail, StringComparison.Ordinal);
        Assert.All(final.Unmet.Concat(final.Fix!.Criteria), u => Assert.DoesNotContain(secret, u, StringComparison.Ordinal));
        Assert.Contains("Uses key", final.Unmet[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("T1,T2,T9", "T10")]
    [InlineData("T01,T07", "T08")]
    [InlineData("alpha,beta", "FIX")]
    public void NextId_Ids_Increments(string ids, string expected) =>
        Assert.Equal(expected, FinalVerification.NextId(ids.Split(',')));
    [Fact]
    public async Task Run_StoredPassThenReopenedTask_VerifiesAgain_INT01()
    {
        var killed = false;
        var crash = new RunnerOptions
        {
            FinalVerification = true,
            CrashPoint = p =>
            {
                if (p == RunnerCrashPoints.AfterReviewPersisted && !killed)
                {
                    killed = true;
                    throw new InvalidOperationException("killed");
                }
            },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(crash));
        var current = _fx.Store.Load(RunnerFixture.Spec).Value;
        var stale = new FinalVerificationState(FinalVerificationStatus.Passed, "old tip", [], [], DateTimeOffset.UnixEpoch);
        var edited = current.State! with { Final = stale, Tasks = [_fx.TaskState("T1") with { Status = DeliveryTaskStatus.Done }] };
        Assert.True(_fx.Store.Save(edited, current.Hash).IsSuccess);
        var reviews = _fx.Reviewer.Calls.Count;

        var report = await Run();

        // DLV-001 reintegrates T1; the stored Passed judged a tip without it, so the verdict is not reused.
        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        Assert.Equal(reviews + 1, _fx.Reviewer.Calls.Count);
        Assert.Single(FinalCalls);
        Assert.NotEqual("old tip", _fx.State().Final!.Detail);
    }

    [Fact]
    public void FinalAfterReopen_KeepsOnlyAFixTaskThatIsInTheState()
    {
        var fix = new FinalFixTask("T2", TaskTier.Normal, ["T1"], ["**"], RunnerFixture.Proof, ["G1"]);
        var final = new FinalVerificationState(FinalVerificationStatus.Failed, "x", [], [], DateTimeOffset.UnixEpoch) { Fix = fix };
        var spec = new SpecState { SpecId = RunnerFixture.Spec, Status = SpecStatus.InProgress, Final = final, Tasks = [new TaskState { TaskId = "T1" }] };

        Assert.Null(ReconcileStep.FinalAfterReopen(spec));
        Assert.Equal(FinalVerificationStatus.FixConfirmed,
            ReconcileStep.FinalAfterReopen(spec with { Tasks = [.. spec.Tasks, new TaskState { TaskId = "T2" }] })!.Status);
    }

    private static readonly RunnerOptions Autonomous = new() { FinalVerification = true, Mode = AutonomyMode.Autonomous };

    [Fact]
    public async Task Run_AutonomousFixPasses_CompletesInOneRun_M2_26()
    {
        FinalAnswers(NotMet);

        var report = await Run(Autonomous);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.Contains("confirmed automatically by Autonomous mode", report.Detail, StringComparison.Ordinal);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.FinalFixConfirmedByMode);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T2").Status);
        Assert.Equal(FinalFixConfirmedBy.Mode, _fx.State().Final!.ConfirmedBy);
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.Equal(2, FinalCalls.Count);
    }

    [Fact]
    public async Task Run_AutonomousFixFailsAgain_CompletesHeldNoLoop_M2_26()
    {
        FinalAnswers(NotMet, NotMet, NotMet);

        var report = await Run(Autonomous);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(RunnerCodes.FinalFailed, report.Code);
        Assert.Equal(2, FinalCalls.Count);
        Assert.Single(_fx.State().Tasks, t => t.TaskId != "T1");
        Assert.Equal(SpecStatus.Completed, _fx.State().Status);
        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code); // autonomy never lands unproven work

        var executed = _fx.Executor.Calls.Count;
        var rerun = await Run(Autonomous);
        Assert.Equal(RunnerCodes.FinalFailed, rerun.Code);
        Assert.Equal(2, FinalCalls.Count);
        Assert.Equal(executed, _fx.Executor.Calls.Count);
    }

    [Fact]
    public async Task Run_GuidedFixPasses_ConfirmsItselfInOneRun_M2_30()
    {
        FinalAnswers(NotMet);

        var report = await Run(new RunnerOptions { FinalVerification = true, Mode = AutonomyMode.Guided });

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.Contains("confirmed automatically by Guided mode", report.Detail, StringComparison.Ordinal);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.FinalFixConfirmedByMode);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T2").Status);
        Assert.Equal(FinalFixConfirmedBy.Mode, _fx.State().Final!.ConfirmedBy);
        Assert.Equal(AutonomyMode.Guided, _fx.State().Final!.ConfirmedMode);
        Assert.Equal("the final-fix task T2 was confirmed automatically by Guided mode", DeliveryRunner.FinalFixConfirmedText(_fx.State().Final!));
        Assert.Equal(2, FinalCalls.Count);
    }

    [Fact]
    public async Task Run_SupervisedFails_StillWaitsForTheHuman_M2_30()
    {
        FinalAnswers(NotMet);

        var options = new RunnerOptions { FinalVerification = true, Mode = AutonomyMode.Supervised };
        var report = await Run(options);

        Assert.Equal(RunEnd.NeedsYou, report.End);
        Assert.Equal(RunnerCodes.FinalFixProposed, report.Code);
        Assert.Null(_fx.State().Final!.ConfirmedBy);
        Assert.DoesNotContain(_fx.Executor.Calls, c => c.Request.Brief.Task.Id == "T2");
    }

    [Fact]
    public async Task ConfirmFinalFix_Human_RecordsConfirmedByHuman_M2_26()
    {
        FinalAnswers(NotMet);
        await Run();

        var confirmed = _fx.Runner(On).ConfirmFinalFix(RunnerFixture.Spec, "confirm_final_fix");

        Assert.Equal(FinalFixConfirmedBy.Human, confirmed.Value.ConfirmedBy);
        Assert.Contains("confirmed by you", DeliveryRunner.FinalFixConfirmedText(confirmed.Value), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_CrashAfterAutoConfirmation_ResumeDeliversFixAndVerifies_M2_26()
    {
        FinalAnswers(NotMet);
        var crashing = Autonomous with
        {
            CrashPoint = p =>
            {
                if (p == RunnerCrashPoints.AfterFinalFixAutoConfirmed)
                    throw new InvalidOperationException("simulated kill");
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(crashing));
        Assert.Equal(FinalVerificationStatus.FixConfirmed, _fx.State().Final!.Status);
        Assert.Equal(FinalFixConfirmedBy.Mode, _fx.State().Final!.ConfirmedBy);
        Assert.DoesNotContain(_fx.Executor.Calls, c => c.Request.Brief.Task.Id == "T2");

        var report = await Run(Autonomous);

        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.Equal(DeliveryTaskStatus.Done, _fx.TaskState("T2").Status);
        Assert.Equal(2, FinalCalls.Count);
        Assert.Contains("confirmed automatically by Autonomous mode", report.Detail, StringComparison.Ordinal);
    }
}
