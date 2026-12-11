using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Tests.Session;
using LibGit2Sharp;

namespace Kodemancer.Presentation.Tests.Intake;

/// <summary>
/// M3-23 review round 2 F-06: a feature delivered on another computer keeps its DRAFT spec folder in the checkout (the app
/// never writes COMPLETED into spec.md). Rebuilt from Git it is saved completed, so the Board neither queues it for approval
/// nor offers it to Start (no final check, no hand-off, no spend).
/// </summary>
public sealed class RebuildDeliveredBoardTests : IDisposable
{
    private static readonly Signature Sig = new("T", "t@example.invalid", DateTimeOffset.UnixEpoch);

    private readonly SessionSandbox _box = new();

    public void Dispose() => _box.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // round 3 F-07: a normal clone, the integration branch never pushed
    public void Rebuild_DeliveredFeatureWithItsDraftSpecFolder_IsCompletedNotQueued_F06(bool noIntegrationRef)
    {
        _box.Approve("021");
        using (var repo = new Repository(_box.Root))
        {
            var tip = repo.Branches["kodemancer/021"].Tip;
            foreach (var task in new[] { "T1", "T2" })
                tip = repo.ObjectDatabase.CreateCommit(Sig, Sig, $"feat(021): {task} - Task {task}\n", tip.Tree, [tip], prettifyMessage: false);
            repo.Refs.UpdateTarget(repo.Refs["refs/heads/kodemancer/021"], tip.Id);
            repo.Refs.UpdateTarget(repo.Refs[repo.Head.CanonicalName], tip.Id); // handed off: the checked-out branch holds the tip
            if (noIntegrationRef)
                repo.Branches.Remove("kodemancer/021");
        }
        Directory.Delete(_box.Paths.StateDir, recursive: true); // a clone: no local state
        Assert.Contains("status: DRAFT", File.ReadAllText(_box.Paths.SpecFile("021")), StringComparison.Ordinal);

        var report = ProjectRebuild.Run(_box.Root, DateTimeOffset.UnixEpoch);

        Assert.Equal((1, 0, 0), (report.Delivered, report.Rebuilt.Count, report.Problems.Count));
        var state = _box.State("021");
        Assert.Equal(SpecStatus.Completed, state.Status);
        Assert.All(state.Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Null(state.BaseBranch);
        Assert.Equal("rebuilt from Git", state.Approval!.ApprovedBy);
        var read = ProjectSnapshotReader.Read(_box.Root, new SnapshotOptions());
        Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error.ToString());
        Assert.DoesNotContain(read.Value.Queue, q => q.SpecId == "021");
        Assert.Null(read.Value.Active);
        Assert.Empty(read.Value.NeedsYou);
        Assert.Null(QueueOrder.NextApproved(_box.Paths).Value); // Start finds nothing to run, so nothing spends
        Assert.False(ProjectRebuild.Needed(_box.Root));
    }
}
