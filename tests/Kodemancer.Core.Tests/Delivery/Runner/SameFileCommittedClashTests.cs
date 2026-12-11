using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-39 (b), review F-05: the person's commits and the feature clash on an asked file in a way a text merge cannot settle (one side
/// removed it, or it is binary); the answer settles it, and only a clash outside the answered files would stop. A kill at each step
/// of the answer resumes to one merge commit and one join.
/// </summary>
public sealed class SameFileCommittedClashTests : IDisposable
{
    private const string Mine = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\nSend a reminder when an invoice is late\n";
    private readonly SameFileWorld _w = new("trunk");

    public void Dispose() => _w.Dispose();

    private async Task Asked()
    {
        var report = await _w.Run();
        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Equal(SameFileSource.Committed, _w.Question.Source);
    }

    private async Task Delivered(SameFileChoice choice)
    {
        Assert.True(_w.Answer(choice).IsSuccess);
        var report = await _w.Run();
        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Equal(_w.FeatureTip, _w.MainTip);
        using var repo = new Repository(_w.Fx.RepoPath);
        Assert.Equal(2, repo.Lookup<Commit>(_w.MainTip).Parents.Count());
    }

    [Theory]
    [InlineData(SameFileChoice.KeepMine)]
    [InlineData(SameFileChoice.KeepAi)]
    public async Task PersonRemovedTheFile_AiChangedIt_TheAnswerSettlesIt(SameFileChoice choice)
    {
        _w.PersonCommits(SameFileWorld.Readme, null);
        await Asked();
        Assert.False(Assert.Single(_w.Question.Files).CanJoin);

        await Delivered(choice);

        Assert.Equal(choice == SameFileChoice.KeepMine ? null : _w.AiWrites[SameFileWorld.Readme], _w.Committed(_w.MainTip!, SameFileWorld.Readme));
    }

    [Theory]
    [InlineData(SameFileChoice.KeepMine)]
    [InlineData(SameFileChoice.KeepAi)]
    public async Task AiRemovedTheFile_PersonChangedIt_TheAnswerSettlesIt(SameFileChoice choice)
    {
        _w.AiWrites.Clear();
        _w.AiWrites["other.txt"] = "something else\n";
        _w.AiDeletes.Add(SameFileWorld.Readme);
        _w.PersonCommits(SameFileWorld.Readme, Mine);
        await Asked();

        await Delivered(choice);

        Assert.Equal(choice == SameFileChoice.KeepMine ? Mine : null, _w.Committed(_w.MainTip!, SameFileWorld.Readme));
        Assert.Equal("something else\n", _w.Committed(_w.MainTip!, "other.txt"));
    }

    [Fact]
    public async Task BinaryFileBothChanged_KeepTheAis_Settled()
    {
        _w.AiWrites[SameFileWorld.Readme] = "the AI's\0binary\n";
        _w.PersonCommits(SameFileWorld.Readme, "mine\0binary\n");
        await Asked();
        Assert.True(_w.Question.Files[0].Binary);

        await Delivered(SameFileChoice.KeepAi);

        Assert.Equal("the AI's\0binary\n", _w.Committed(_w.MainTip!, SameFileWorld.Readme));
    }

    [Theory]
    [InlineData(RunnerCrashPoints.AfterSameFileBackedUp)]
    [InlineData(RunnerCrashPoints.AfterSameFileJoined)]
    [InlineData(RunnerCrashPoints.BeforeSameFileCommitted)]
    [InlineData(RunnerCrashPoints.AfterSameFileCommitted)]
    public async Task JoinBoth_KilledAtEachStep_Resumes_OneMergeCommit_OneJoin(string point)
    {
        var mine = _w.PersonCommits(SameFileWorld.Readme, Mine);
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _w.Run(_w.KilledAt(point)));
        Assert.Equal(mine, _w.MainTip);
        var report = await _w.Run();

        Assert.Equal(HandoffCodes.Delivered, report.Handoff?.Code);
        Assert.Single(_w.Joiner.Calls);
        Assert.Equal(Mine + "Download all invoices as a CSV file\n", _w.Committed(_w.MainTip!, SameFileWorld.Readme));
        using var repo = new Repository(_w.Fx.RepoPath);
        var tip = repo.Lookup<Commit>(_w.MainTip);
        Assert.Equal(2, tip.Parents.Count());
        Assert.Equal(mine, tip.Parents.Last().Sha);
        Assert.DoesNotContain(tip.Parents.First().Message, "your answer", StringComparison.Ordinal);
    }
}
