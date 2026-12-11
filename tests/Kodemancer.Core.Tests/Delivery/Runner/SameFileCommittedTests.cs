using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-39 (b): the person committed, on their own branch (<c>trunk</c>, checked out nowhere), a change to a file the feature changed
/// too. M3-36's catch-up never merges it alone; the hand-off asks. The answer becomes one merge commit on the feature's branch (first
/// parent the feature, second the person's branch, nothing of theirs rewritten), every goal is checked again, then trunk is
/// fast-forwarded.
/// </summary>
public sealed class SameFileCommittedTests : IDisposable
{
    private const string Mine = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\nSend a reminder when an invoice is late\n";
    private readonly SameFileWorld _w = new("trunk");

    public void Dispose() => _w.Dispose();

    private async Task<string> Asked()
    {
        var mine = _w.PersonCommits(SameFileWorld.Readme, Mine);
        var report = await _w.Run();
        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Contains(report.Warnings, w => w.Code == RunnerCodes.BaseSameFile);
        return mine;
    }

    private int Parents(string sha)
    {
        using var repo = new Repository(_w.Fx.RepoPath);
        return repo.Lookup<Commit>(sha).Parents.Count();
    }

    [Fact]
    public async Task Run_PersonCommittedTheSameFile_Asked_NothingMerged_TrunkUntouched()
    {
        var mine = await Asked();

        var q = _w.Question;
        Assert.Equal((SameFileSource.Committed, SameFileStage.Asked, mine), (q.Source, q.Stage, q.BaseTip));
        var f = Assert.Single(q.Files);
        Assert.NotNull(f.Mine!.Blob);
        Assert.Equal(mine, _w.MainTip);
        Assert.Equal(1, Parents(_w.FeatureTip));
    }

    [Fact]
    public async Task Run_PersonCommittedAnotherFileOnly_BroughtInAlone_Delivered()
    {
        _w.PersonCommits("person.txt", "mine\n");

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Null(_w.Fx.State().SameFile);
    }

    [Theory]
    [InlineData(SameFileChoice.KeepMine, Mine)]
    [InlineData(SameFileChoice.KeepAi, null)]
    public async Task Answer_MergeCommitWithTheChosenVersion_CheckedAgain_TrunkFastForwarded(SameFileChoice choice, string? expected)
    {
        var mine = await Asked();
        Assert.True(_w.Answer(choice).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(_w.FeatureTip, _w.MainTip);
        Assert.Equal(2, Parents(_w.MainTip!));
        Assert.True(GitBranches.IsAncestor(_w.Fx.Main, mine, _w.MainTip!).Value); // the person's commit kept as it was
        Assert.Equal(expected ?? _w.AiWrites[SameFileWorld.Readme], _w.Committed(_w.MainTip!, SameFileWorld.Readme));
        Assert.Equal(2, _w.FinalCalls); // their commits came in: every goal is checked again, whatever the answer
        var notKept = Assert.Single(_w.Backups.List().Value, b => b.Shown);
        Assert.Equal(choice == SameFileChoice.KeepMine ? BackupKind.Ai : BackupKind.Yours, notKept.Kind);
    }

    [Fact]
    public async Task JoinBoth_ModelJoinsTheCommittedVersions_CheckedAgain_Delivered()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Single(_w.Joiner.Calls);
        Assert.Equal(Mine + "Download all invoices as a CSV file\n", _w.Committed(_w.MainTip!, SameFileWorld.Readme));
    }

    [Fact]
    public async Task Answer_TrunkMovedAgain_NothingApplied_AskedAgain()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.KeepMine).IsSuccess);
        var moved = _w.PersonCommits("person.txt", "more\n");

        var report = await _w.Run();

        Assert.Contains(report.Warnings, w => w.Code == SameFileCodes.Changed);
        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Equal(moved, _w.Question.BaseTip);
        Assert.Equal(moved, _w.MainTip);
    }

    [Fact]
    public async Task Run_NoFinalCheck_NotAsked_LeftAsBefore()
    {
        _w.PersonCommits(SameFileWorld.Readme, Mine);

        var report = await _w.Run(_w.Options() with { FinalVerification = false });

        Assert.Equal(HandoffCodes.BaseMoved, report.Handoff?.Code);
        Assert.Null(_w.Fx.State().SameFile);
    }
}
