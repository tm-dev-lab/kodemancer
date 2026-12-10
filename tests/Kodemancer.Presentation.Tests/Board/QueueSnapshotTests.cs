using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Tests.Board;

/// <summary>M3-08: the board's queue follows the persisted order; ideas created and turned into drafts read as ideas and planning.</summary>
public sealed class QueueSnapshotTests
{
    [Fact]
    public void Read_PersistedOrder_QueueFollowsItWithPositions()
    {
        using var repo = AppFixtures.Base();
        var paths = new DeliveryPaths(repo.Root);
        Assert.True(QueueOrder.MoveUp(paths, "013").IsSuccess);
        Assert.True(QueueOrder.MoveUp(paths, "013").IsSuccess);

        var snap = AppFixtures.Read(repo);

        Assert.Equal([(1, "013"), (2, "011"), (3, "012")], snap.Queue.Select(q => (q.Position, q.SpecId)));
        Assert.Empty(snap.Problems);
    }

    [Fact]
    public void Read_CorruptQueueFile_SpecOrderAndACodedProblem()
    {
        using var repo = AppFixtures.Base();
        var paths = new DeliveryPaths(repo.Root);
        Directory.CreateDirectory(paths.StateDir);
        File.WriteAllText(paths.QueueFile, "{oops");

        var snap = AppFixtures.Read(repo);

        Assert.Equal(["011", "012", "013"], snap.Queue.Select(q => q.SpecId));
        Assert.Contains(snap.Problems, p => p.Code == QueueCodes.QueueUnreadable);
    }

    [Fact]
    public void Read_IdeaCreatedThenDrafted_MovesFromIdeasToPlanning()
    {
        using var repo = AppFixtures.Base();
        var paths = new DeliveryPaths(repo.Root);
        var id = IdeaService.Create(paths, "Export to CSV", TimeProvider.System).Value;

        var before = AppFixtures.Read(repo);
        Assert.Contains(before.Ideas, i => i.SpecId == id && i.Title == "Export to CSV");
        Assert.DoesNotContain(before.Queue, q => q.SpecId == id);

        Assert.Null(IdeaService.ToDraft(paths, id));
        var after = AppFixtures.Read(repo);

        Assert.DoesNotContain(after.Ideas, i => i.SpecId == id);
        var queued = Assert.Single(after.Queue, q => q.SpecId == id);
        Assert.Equal(QueueStatus.Planning, queued.Status);
        Assert.Equal("Export to CSV", queued.Title);
        Assert.Empty(after.Problems);
    }
}
