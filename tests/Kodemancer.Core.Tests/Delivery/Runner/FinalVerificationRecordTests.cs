using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-13: what the final verification keeps for the app's Final check page: the proof as rerun on the tip and each global
/// criterion as judged, with the reviewer's words (redacted, DLV-048); and "Check again" on a hand-off that was left as is.
/// </summary>
public sealed class FinalVerificationRecordTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end"), new GlobalCriterion("G2", "It stays small"), new GlobalCriterion("G3", "It is documented")], []);

    private static readonly RunnerOptions Supervised = new() { FinalVerification = true, Mode = AutonomyMode.Supervised };

    public FinalVerificationRecordTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private async Task<RunReport> Run(RunnerOptions options)
    {
        while (true)
        {
            var report = await _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, Spec);
            if (report.Code != RunnerCodes.Acceptance || report.TaskId is not { } id)
                return report;
            Assert.True(_fx.Runner(options).Unblock(RunnerFixture.Spec, id == T1.Id ? T1 : _fx.State().Final!.Fix!.ToDocument(), "accept", null).IsSuccess);
        }
    }

    private void FinalAnswer(Func<ReviewRequest, ReviewSessionResult> final) =>
        _fx.Reviewer.Default = r => r.Task.Id == FinalVerification.ScratchId ? final(r) : FakeReviewer.Approve(r);

    private static CriterionVerdict Verdict(int id, CriterionStatus status, string words) => new(id, status, new CriterionEvidence(words, []));

    [Fact]
    public async Task Run_Judged_KeepsEachCriterionWithTheReviewersWords_AndTheRerunProof()
    {
        var secret = "sk-" + "test0123456789abcdefghijklmnop";
        FinalAnswer(r => FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, []), [3])
            with
            {
                MetCriteria = [2],
                NotMetCriteria = [1, 3],
                Judged = [Verdict(1, CriterionStatus.NotMet, "the file has 11 columns; key " + secret), Verdict(2, CriterionStatus.Met, "a test used 61 MB"),
                    Verdict(3, CriterionStatus.Met, "cites a file that is not there")],
            });

        var report = await Run(Supervised);

        Assert.Equal(RunnerCodes.FinalFixProposed, report.Code);
        var final = _fx.State().Final!;
        Assert.Equal(
            [("G1", FinalCriterionStatus.NotMet), ("G2", FinalCriterionStatus.Met), ("G3", FinalCriterionStatus.Unverified)],
            final.Criteria.Select(c => (c.Ref, c.Status)));
        Assert.Equal("a test used 61 MB", final.Criteria[1].Evidence);
        Assert.Null(final.Criteria[2].Evidence); // DLV-055: evidence the app found wrong is not shown as evidence
        Assert.StartsWith("the file has 11 columns", final.Criteria[0].Evidence, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, final.Criteria[0].Evidence, StringComparison.Ordinal);
        var proof = Assert.Single(final.Proofs);
        Assert.Equal(("dotnet test", (int?)0), (proof.Command, proof.ExitCode));
    }

    [Fact]
    public async Task Run_Approved_CountsEveryCriterionMet()
    {
        var report = await Run(Supervised);

        Assert.True(RunnerCodes.FinalPassed == report.Code, report.Detail);
        Assert.All(_fx.State().Final!.Criteria, c => Assert.Equal(FinalCriterionStatus.Met, c.Status));
        Assert.Equal(3, _fx.State().Final!.Criteria.Count);
    }

    [Fact]
    public async Task Run_ProofFailsOnTip_KeepsTheFailedRunAndNoCriteria()
    {
        _fx.ProofFake.Script.Enqueue(Kodemancer.Core.Delivery.Proof.ProofStatus.Passed); // T1's own proof
        _fx.ProofFake.Script.Enqueue(Kodemancer.Core.Delivery.Proof.ProofStatus.Failed); // the rerun on the tip

        await Run(Supervised);

        var final = _fx.State().Final!;
        Assert.Equal(FinalVerificationStatus.FixProposed, final.Status);
        Assert.Equal(1, Assert.Single(final.Proofs).ExitCode);
        Assert.Empty(final.Criteria);
    }

    [Fact]
    public async Task Confirm_KeepsTheRecord()
    {
        FinalAnswer(r => FakeReviewer.Result(ReviewSessionStatus.Reviewed, r, new ReviewOutcome(ReviewVerdict.ChangesRequested, [], [], [], false, []))
            with { NotMetCriteria = [1], MetCriteria = [2, 3] });
        await Run(Supervised);

        var confirmed = _fx.Runner(Supervised).ConfirmFinalFix(RunnerFixture.Spec, "confirm_final_fix");

        Assert.True(confirmed.IsSuccess);
        Assert.Equal(3, _fx.State().Final!.Criteria.Count);
        Assert.Single(_fx.State().Final!.Proofs);
    }

    [Fact]
    public void HandoffAgain_NotCompleted_IsRefused()
    {
        var again = _fx.Runner(Supervised).HandoffAgain(RunnerFixture.Spec);

        Assert.Equal(RunnerCodes.NotWaiting, again.Error.Code);
    }

    [Fact]
    public async Task HandoffAgain_AfterTheWayIsClear_DeliversAndSaves()
    {
        // The user's base: a branch checked out nowhere, at the commit the integration branch started from (as DeliveryRunnerTests).
        var start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, "refs/heads/trunk", GitRefs.Absent, start, "test", WorktreeFixture.Identity).IsSuccess);
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = start }, loaded.Hash).IsSuccess);
        var options = new RunnerOptions();
        var report = await _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);
        Assert.Equal(RunEnd.Completed, report.End);
        // Recorded as left as is, with trunk not moved (as if files had been in the way); a run for the same tip reuses it.
        var tip = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, "refs/heads/trunk", tip, start, "test", WorktreeFixture.Identity).IsSuccess);
        var current = _fx.Store.Load(RunnerFixture.Spec).Value;
        var left = current.State!.Handoff! with { Code = HandoffCodes.FilesInTheWay, Detail = "in the way" };
        Assert.True(_fx.Store.Save(current.State! with { Handoff = left }, current.Hash).IsSuccess);
        Assert.Equal(HandoffCodes.FilesInTheWay, (await _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None)).Handoff?.Code);

        var again = _fx.Runner(options).HandoffAgain(RunnerFixture.Spec);

        Assert.True(again.IsSuccess, again.IsSuccess ? null : again.Error.ToString());
        Assert.Equal(HandoffCodes.Delivered, again.Value.Code);
        Assert.Equal(tip, GitRefs.Tip(_fx.Main, "refs/heads/trunk").Value);
        Assert.True(_fx.State().Handoff!.IsDelivered);
        Assert.Equal(again.Value, _fx.Runner(options).HandoffAgain(RunnerFixture.Spec).Value); // delivered: returned as it is
    }
}
