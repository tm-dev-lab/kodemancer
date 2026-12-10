using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>M3-08: the queue order file, its reconcile with the disk, Move up, and which approved feature starts next.</summary>
public sealed class QueueOrderTests : IDisposable
{
    private readonly HostingSandbox _box = new();

    private DeliveryPaths Paths => new(_box.Repo);

    public void Dispose() => _box.Dispose();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private void Feature(string id, SpecStatus? state = null, bool approved = false, DeliveryTaskStatus task = DeliveryTaskStatus.Todo)
    {
        Directory.CreateDirectory(Paths.SpecDir(id));
        File.WriteAllText(Paths.SpecFile(id), $"---\nid: \"{id}\"\ntitle: Feature {id}\nstatus: DRAFT\n---\n");
        if (state is { } s)
        {
            var saved = new StateStore(Paths).Save(new SpecState
            {
                SpecId = id,
                Status = s,
                Approval = approved ? new SpecApproval(DateTimeOffset.UnixEpoch, "test", "hash") : null,
                Tasks = [new TaskState { TaskId = "T1", Status = task }],
            }, null);
            Assert.True(saved.IsSuccess);
        }
    }

    [Fact]
    public void Reconcile_DropsUnknownAndAppendsNewInGivenOrder()
    {
        var order = QueueOrder.Reconcile(["003", "gone", "001"], ["001", "002", "003", "004"]);

        Assert.Equal(["003", "001", "002", "004"], order);
    }

    [Fact]
    public void Order_NoFile_IsSpecOrderWithoutProblem()
    {
        Feature("002");
        Feature("001");

        var read = QueueOrder.Order(Paths).Value;

        Assert.Equal(["001", "002"], read.Order);
        Assert.Null(read.Problem);
        Assert.False(File.Exists(Paths.QueueFile)); // reading never writes
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":1,\"order\":[\"../x\"]}")]
    [InlineData("[]")]
    public void Order_CorruptFile_RecoversToSpecOrderWithCode(string content)
    {
        Feature("001");
        Feature("002");
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(Paths.QueueFile, content);

        var read = QueueOrder.Order(Paths).Value;

        Assert.Equal(["001", "002"], read.Order);
        Assert.Equal(QueueCodes.QueueUnreadable, read.Problem!.Code);
    }

    [Fact]
    public void Order_SkipsIdeasAndCompleted()
    {
        Feature("001", SpecStatus.Completed, approved: true, task: DeliveryTaskStatus.Done);
        Feature("002");
        Assert.True(IdeaService.Create(Paths, "Later", TimeProvider.System).IsSuccess); // 003

        Assert.Equal(["002"], QueueOrder.Order(Paths).Value.Order);
    }

    [Fact]
    public void MoveUp_SwapsWithPrevious_PersistsAndKeepsAcrossNewFeatures()
    {
        Feature("001");
        Feature("002");
        Feature("003");

        Assert.Equal(["001", "003", "002"], QueueOrder.MoveUp(Paths, "003").Value);
        Assert.Equal(["003", "001", "002"], QueueOrder.MoveUp(Paths, "003").Value);
        Assert.Equal(["003", "001", "002"], QueueOrder.MoveUp(Paths, "003").Value); // first stays first
        Feature("004");

        Assert.Equal(["003", "001", "002", "004"], QueueOrder.Order(Paths).Value.Order);
        Assert.Empty(Directory.GetFiles(Paths.StateDir, "*.tmp"));
    }

    [Fact]
    public void MoveUp_Unknown_IsNotInQueue()
    {
        Feature("001");

        Assert.Equal(QueueCodes.NotInQueue, QueueOrder.MoveUp(Paths, "009").Error.Code);
    }

    [Fact]
    public void MoveUp_OverCorruptFile_RewritesIt()
    {
        Feature("001");
        Feature("002");
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(Paths.QueueFile, "{");

        Assert.Equal(["002", "001"], QueueOrder.MoveUp(Paths, "002").Value);
        Assert.Null(QueueOrder.Load(Paths).Problem);
    }

    [Fact]
    public void NextApproved_FirstApprovedInQueueOrder_SkipsUnapproved()
    {
        Feature("001");
        Feature("002", SpecStatus.Draft, approved: true);
        Feature("003", SpecStatus.Draft, approved: true);
        QueueOrder.MoveUp(Paths, "003");

        Assert.Equal("003", QueueOrder.NextApproved(Paths).Value);
    }

    [Theory]
    [InlineData(SpecStatus.Blocked, DeliveryTaskStatus.Blocked)]
    [InlineData(SpecStatus.InProgress, DeliveryTaskStatus.NeedsYou)]
    public void NextApproved_ActiveFeatureBlockedOrNeedsYou_HoldsTheQueue(SpecStatus status, DeliveryTaskStatus task)
    {
        Feature("001", status, approved: true, task: task);
        Feature("002", SpecStatus.Draft, approved: true);

        Assert.Null(QueueOrder.NextApproved(Paths).Value);
    }

    [Theory]
    [InlineData(SpecStatus.Blocked, DeliveryTaskStatus.Blocked)]
    [InlineData(SpecStatus.InProgress, DeliveryTaskStatus.NeedsYou)]
    public void NextApproved_FeatureParkedByAutonomous_QueueGoesOnPastIt_M3_24(SpecStatus status, DeliveryTaskStatus task)
    {
        Feature("001", status, approved: true, task: task);
        var store = new StateStore(Paths);
        var current = store.Load("001").Value;
        Assert.True(store.Save(current.State! with { Parked = new Core.Delivery.Autonomy.FeaturePark("rejections", "T1", DateTimeOffset.UnixEpoch) }, current.Hash).IsSuccess);
        Feature("002", SpecStatus.Draft, approved: true);

        // (7) the parked feature waits in Needs you; the next approved feature starts, never the parked one again.
        Assert.Equal("002", QueueOrder.NextApproved(Paths).Value);
        Assert.Null(ProjectGate.FindActive(Paths).Value);
    }

    [Fact]
    public void QueueFile_IsNotTakenForASpecState()
    {
        Feature("001", SpecStatus.Draft, approved: true);
        QueueOrder.MoveUp(Paths, "001");

        Assert.Equal(Path.Combine(Paths.StateDir, "project.queue.json"), Paths.QueueFile);
        Assert.True(File.Exists(Paths.QueueFile));
        Assert.False(DeliveryIds.IsValid(Path.GetFileNameWithoutExtension(Paths.QueueFile))); // no spec id can name it
        Assert.True(ProjectGate.FindActive(Paths).IsSuccess); // the gate lists state/*.json and must skip the queue file
        Assert.Equal("001", QueueOrder.NextApproved(Paths).Value);
    }

    [Fact]
    public void SpecNamedQueue_HasItsOwnStateApartFromTheQueueFile()
    {
        Feature("001", SpecStatus.Draft, approved: true);
        Feature("queue", SpecStatus.InProgress, approved: true, task: DeliveryTaskStatus.InProgress);
        var stateBefore = File.ReadAllBytes(Paths.StateFile("queue"));

        Assert.Equal(["queue", "001"], QueueOrder.MoveUp(Paths, "queue").Value);

        Assert.NotEqual(Paths.StateFile("queue"), Paths.QueueFile);
        Assert.Equal(stateBefore, File.ReadAllBytes(Paths.StateFile("queue"))); // saving the order left the spec's state alone
        Assert.Equal(SpecStatus.InProgress, new StateStore(Paths).Load("queue").Value.State!.Status);
        Assert.Equal(["queue", "001"], QueueOrder.Order(Paths).Value.Order);
        Assert.Null(QueueOrder.Order(Paths).Value.Problem);
        Assert.Equal("queue", ProjectGate.FindActive(Paths).Value!.SpecId); // the gate still sees the active "queue" spec
        Assert.Null(QueueOrder.NextApproved(Paths).Value); // and it holds the queue
    }

    [Fact]
    public void Idea_CreateThenToDraft_BecomesPlannerProgress()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        Feature("007");

        var id = IdeaService.Create(Paths, "Dark \"PDF\" theme", clock).Value;

        Assert.Equal("008", id);
        var header = SpecHeader.Parse(File.ReadAllText(Paths.SpecFile(id))).Value;
        Assert.True(header.IsIdea);
        Assert.Equal("Dark \"PDF\" theme", header.Title);
        Assert.Equal("2026-12-10", header.Date);

        Assert.Null(IdeaService.ToDraft(Paths, id));
        Assert.False(File.Exists(Paths.SpecFile(id)));
        var planner = new Core.Delivery.Planner.PlannerStore(Paths, id).Load().Value!;
        Assert.Equal("Dark \"PDF\" theme", planner.Request);
        Assert.Equal(IdeaCodes.NotAnIdea, IdeaService.ToDraft(Paths, id)!.Code);
        Assert.Equal(IdeaCodes.NotAnIdea, IdeaService.ToDraft(Paths, "007")!.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("two\nlines")]
    public void Idea_BadTitle_IsCoded(string title)
    {
        Assert.Equal(IdeaCodes.InvalidTitle, IdeaService.Create(Paths, title, TimeProvider.System).Error.Code);
    }
}
