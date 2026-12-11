using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-36: the person's branch (<c>trunk</c>) moved on while the feature was built. It is brought into the feature's branch
/// locally, the final check runs again on the result, and only then is trunk fast-forwarded; trunk itself is never rewritten.
/// A file changed on both sides is never resolved automatically: left as today. Kills on both sides of the ref move resume.
/// </summary>
public sealed class BaseCatchUpTests : IDisposable
{
    private const string Trunk = "refs/heads/trunk";
    private readonly RunnerFixture _fx = new();
    private readonly string _start;

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    private static readonly SpecDocument Spec = new(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "",
        [new GlobalCriterion("G1", "It works end to end")], []);

    public BaseCatchUpTests()
    {
        _fx.Approve("T1");
        _start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, GitRefs.Absent, _start, "test", WorktreeFixture.Identity).IsSuccess);
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = _start }, loaded.Hash).IsSuccess);
    }

    public void Dispose() => _fx.Dispose();

    private static RunnerOptions Guided => new() { FinalVerification = true, Mode = AutonomyMode.Guided };

    private string? TrunkTip => GitRefs.Tip(_fx.Main, Trunk).Value;

    private string FeatureTip => GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;

    private int FinalCalls => _fx.Reviewer.Calls.Count(c => c.Task.Id == FinalVerification.ScratchId);

    private Task<RunReport> Run(RunnerOptions options) =>
        _fx.Runner(options).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, Spec);

    /// <summary>The person's own commit on trunk (one file).</summary>
    private string PersonCommits(string path, string text = "mine\n")
    {
        var tip = TrunkTip!;
        var commit = GitFileCommit.Create(_fx.Main, tip, new Dictionary<string, byte[]> { [path] = System.Text.Encoding.UTF8.GetBytes(text) },
            "person's work\n", WorktreeFixture.Identity, DateTimeOffset.UnixEpoch).Value;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, tip, commit, "test", WorktreeFixture.Identity).IsSuccess);
        return commit;
    }

    private int ParentCount(string sha)
    {
        using var repo = new LibGit2Sharp.Repository(_fx.RepoPath);
        return LibGit2Sharp.RepositoryExtensions.Lookup<LibGit2Sharp.Commit>(repo, sha).Parents.Count();
    }

    private bool Holds(string commit, string path) => GitTreeReader.ReadFile(_fx.Main, commit, path).Value is not null;

    [Fact]
    public async Task Run_TrunkMovedWithAnotherFile_BroughtInCheckedAndDelivered_NothingRewritten()
    {
        var mine = PersonCommits("person.txt");

        var report = await Run(Guided);

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.BaseBroughtIn);
        Assert.Equal(FeatureTip, TrunkTip); // a fast-forward: the person's commit is kept as it was
        Assert.True(GitBranches.IsAncestor(_fx.Main, mine, TrunkTip!).Value);
        Assert.True(Holds(TrunkTip!, "person.txt") && Holds(TrunkTip!, "T1.txt"));
        Assert.Equal(1, FinalCalls); // checked once, on the work as it landed
        Assert.Equal(FinalVerificationStatus.Passed, _fx.State().Final!.Status);
    }

    [Fact]
    public async Task Run_TrunkChangedAFileTheFeatureChanged_NeverResolvedAlone_Asked()
    {
        var mine = PersonCommits("T1.txt", "the person's version\n");

        var report = await Run(Guided);

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code); // M3-39: the question, never a merge made alone
        var same = Assert.Single(report.Warnings, w => w.Code == RunnerCodes.BaseSameFile);
        Assert.Contains("T1.txt", same.Detail, StringComparison.Ordinal);
        Assert.Equal(mine, TrunkTip);
        Assert.Equal(1, ParentCount(FeatureTip)); // no merge made
    }

    [Fact]
    public async Task Run_AgainAfterDeliveryAndMoreWorkOnTrunk_NothingBroughtIn_NothingSpent()
    {
        Assert.Equal(HandoffCodes.Delivered, (await Run(Guided)).Handoff?.Code);
        var mine = PersonCommits("person.txt");
        var feature = FeatureTip;

        var report = await Run(Guided);

        Assert.DoesNotContain(report.Warnings, w => w.Code == RunnerCodes.BaseBroughtIn);
        Assert.Equal((1, mine, feature), (FinalCalls, TrunkTip, FeatureTip));
    }

    [Fact]
    public async Task Run_TrunkRewrittenSinceApproval_NotGuessedAt()
    {
        string elsewhere;
        using (var repo = new LibGit2Sharp.Repository(_fx.RepoPath))
        {
            // History rewritten: a commit that does not hold the approval point (no parent at all).
            var start = LibGit2Sharp.RepositoryExtensions.Lookup<LibGit2Sharp.Commit>(repo, _start);
            var sig = new LibGit2Sharp.Signature("P", "p@example.invalid", DateTimeOffset.UnixEpoch);
            elsewhere = repo.ObjectDatabase.CreateCommit(sig, sig, "rewritten\n", start.Tree, [], prettifyMessage: false).Sha;
        }
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, _start, elsewhere, "test", WorktreeFixture.Identity).IsSuccess);

        var report = await Run(Guided);

        Assert.DoesNotContain(report.Warnings, w => w.Code == RunnerCodes.BaseBroughtIn);
        Assert.False(report.Handoff!.IsDelivered);
        Assert.Equal(elsewhere, TrunkTip);
    }

    [Fact]
    public async Task Run_NoFinalCheck_LeftAsToday()
    {
        PersonCommits("person.txt");

        var report = await Run(new RunnerOptions { Mode = AutonomyMode.Guided });

        Assert.Equal(HandoffCodes.BaseMoved, report.Handoff?.Code); // nothing would check the merged work
        Assert.DoesNotContain(report.Warnings, w => w.Code == RunnerCodes.BaseBroughtIn);
    }

    /// <summary>Trunk moves during the final check: the first run passes and stops at the hand-off; the next run catches up.</summary>
    private async Task MovedDuringTheCheck()
    {
        _fx.Reviewer.Default = r =>
        {
            if (r.Task.Id == FinalVerification.ScratchId && FinalCalls == 1)
                PersonCommits("person.txt");
            return FakeReviewer.Approve(r);
        };
        var first = await Run(Guided);
        Assert.Equal(HandoffCodes.BaseMoved, first.Handoff?.Code);
        Assert.Equal(FinalVerificationStatus.Passed, _fx.State().Final!.Status);
    }

    [Fact]
    public async Task Run_CheckAgainAfterTrunkMoved_PassedCheckRunsAgainOnTheMerge_ThenDelivered()
    {
        await MovedDuringTheCheck();

        var report = await Run(Guided);

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(2, FinalCalls); // an earlier pass never stands for the merged work
        Assert.Equal(FeatureTip, TrunkTip);
    }

    [Theory]
    [InlineData(RunnerCrashPoints.BeforeBaseBroughtIn)]
    [InlineData(RunnerCrashPoints.AfterBaseBroughtIn)]
    public async Task Run_KilledAroundTheMove_NeverHandedOffUnchecked_ResumesAndDelivers(string point)
    {
        await MovedDuringTheCheck();
        var before = FeatureTip;
        var killed = false;
        var options = Guided with
        {
            CrashPoint = p =>
            {
                if (p == point && !killed)
                {
                    killed = true;
                    throw new InvalidOperationException("killed");
                }
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options));

        Assert.Equal(FinalVerificationStatus.Unavailable, _fx.State().Final!.Status); // re-armed before the ref moved
        Assert.Equal(point == RunnerCrashPoints.BeforeBaseBroughtIn, FeatureTip == before);
        Assert.NotEqual(FeatureTip, TrunkTip);

        var report = await Run(options);

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(2, FinalCalls);
        Assert.Equal(2, ParentCount(TrunkTip!));
    }
}
