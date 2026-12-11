using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;
using Kodemancer.Testing.Repos;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Tests.Board;

/// <summary>The snapshot of the mockups' frames 2 and 5, read from the fixture repositories.</summary>
public sealed class ProjectSnapshotReaderTests
{
    [Fact]
    public void Read_Frame2_DrawsTheLiveLane()
    {
        using var repo = AppFixtures.Live();

        var snap = AppFixtures.Read(repo);

        Assert.Equal(("invoicer", "main", true), (snap.ProjectName, snap.Branch, snap.HasDeliveryFolder));
        var lane = Assert.IsType<LaneView>(snap.Active);
        Assert.Equal(("012", "Export invoices as CSV", FeatureActivity.Running), (lane.SpecId, lane.Title, lane.Activity));
        Assert.Equal((2, 5), (lane.Delivered, lane.Total));
        // T03's "Waiting for you" in frame 2 is a command approval live in the broker (M3-10); on disk T03 is building.
        Assert.Equal(
            [("T01", BoardColumn.Delivered, CardBadge.None), ("T02", BoardColumn.Delivered, CardBadge.None), ("T03", BoardColumn.Building, CardBadge.None),
             ("T04", BoardColumn.Ready, CardBadge.None), ("T05", BoardColumn.Ready, CardBadge.None)],
            lane.Cards.Select(c => (c.TaskId, c.Column, c.Badge)));
        var t03 = lane.Cards[2];
        Assert.Equal(("Stream large exports in pages of 1,000", 2, 1, TaskTier.Normal, "gpt-5", 1.52m),
            (t03.Title, t03.Attempt, t03.Rejections, t03.Tier, t03.Model, t03.Usd));
        Assert.All(lane.Cards.Take(2), c => Assert.Matches("^[0-9a-f]{40}$", c.Commit!));
        Assert.Equal(new RunningLine(RunningKind.Running, "T03", 2, TaskTier.Normal, "gpt-5", TaskPhase.Executing), lane.Running);
        Assert.Equal((4.68m, 15.00m, 0), (lane.Spend.Usd, lane.Spend.CapUsd, lane.Spend.SkippedLines));
        Assert.Equal(0.312, lane.Spend.Fraction!.Value, precision: 3);
        Assert.Equal([("claude-opus-4-5", 450_000L), ("gemini-2.5-flash", 249_000L), ("gpt-5", 742_000L)],
            lane.TokensPerModel.Select(m => (m.Model, m.Tokens)));
        Assert.Empty(lane.Problems);
        Assert.Empty(snap.Problems);
    }

    [Fact]
    public void Read_Frame2_QueueIdeasAndNeedsYou()
    {
        using var repo = AppFixtures.Live();

        var snap = AppFixtures.Read(repo);

        Assert.Equal(
            [new QueueItem(1, "011", "Rate-limit login attempts", QueueStatus.Approved, 5, 0), new QueueItem(2, "013", "Multi-currency totals", QueueStatus.Planning, 0, 2)],
            snap.Queue);
        Assert.Equal([new IdeaItem("014", "Dark theme for PDF invoices", "2026-12-08")], snap.Ideas);
        Assert.Empty(snap.NeedsYou);
    }

    [Fact]
    public void Read_Frame5_BlockedTaskKeepsItsColumnAndTheLaneStops()
    {
        using var repo = AppFixtures.Blocked();

        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var lane = snap.Active!;
        Assert.Equal((FeatureActivity.Blocked, SpecStatus.Blocked, 3, 5), (lane.Activity, lane.Status, lane.Delivered, lane.Total));
        var t04 = lane.Cards[3];
        Assert.Equal((BoardColumn.Reviewing, CardBadge.Blocked, 3, 3, "rejections"), (t04.Column, t04.Badge, t04.Attempt, t04.Rejections, t04.BlockCode));
        Assert.Equal((TaskTier.Complex, 2.64m), (t04.Tier, t04.Usd));
        Assert.Equal(new RunningLine(RunningKind.Blocked, "T04", 3, TaskTier.Complex, "claude-opus-4-5", TaskPhase.Reviewing), lane.Running);
        Assert.Equal(7.51m, lane.Spend.Usd);
        Assert.Equal([("claude-opus-4-5", 702_000L), ("gemini-2.5-flash", 249_000L), ("gpt-5", 1_210_000L)],
            lane.TokensPerModel.Select(m => (m.Model, m.Tokens)));
        Assert.Equal([new NeedsYouItem("012", "T04", null, "rejections")], snap.NeedsYou.Select(i => i with { Facts = null }));
        Assert.Equal(["011", "013"], snap.Queue.Select(q => q.SpecId));
    }

    [Fact]
    public void Read_LockNotLive_LaneIsStoppedOnTheStartedTask()
    {
        using var repo = AppFixtures.Live();

        var lane = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)).Active!;

        Assert.Equal(FeatureActivity.InProgress, lane.Activity);
        Assert.Equal((RunningKind.Stopped, "T03"), (lane.Running!.Kind, lane.Running.TaskId));
    }

    /// <summary>A parked approval is saved when the run ends (TaskRun.Park): NEEDS_YOU keeps the column with a badge.</summary>
    [Fact]
    public void Read_ParkedApproval_WaitsForYouWithABadge()
    {
        using var repo = AppFixtures.Live();
        SetStatus(repo, "T03", "\"status\": \"NEEDS_YOU\", \"resume_status\": \"IN_PROGRESS\", "
            + "\"needs_you\": [{\"kind\": \"PENDING_APPROVAL\", \"detail\": \"d\", \"at\": \"2026-12-10T13:41:00+00:00\"}]");

        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var t03 = snap.Active!.Cards[2];
        Assert.Equal((BoardColumn.Building, CardBadge.NeedsYou, NeedsYouKind.PendingApproval), (t03.Column, t03.Badge, t03.WaitingFor));
        Assert.Equal((FeatureActivity.NeedsYou, RunningKind.WaitingForYou, "T03"), (snap.Active.Activity, snap.Active.Running!.Kind, snap.Active.Running.TaskId));
        Assert.Equal([new NeedsYouItem("012", "T03", NeedsYouKind.PendingApproval, "pending_approval")], snap.NeedsYou.Select(i => i with { Facts = null }));
    }

    /// <summary>BLUEPRINT §4.1: only the waiting task waits; a live run names the task it is working on.</summary>
    [Fact]
    public void Read_RunningWithAWaitingTask_LineNamesTheTaskInFlight()
    {
        using var repo = AppFixtures.Live();
        SetStatus(repo, "T03", "\"status\": \"NEEDS_YOU\", \"resume_status\": \"IN_PROGRESS\", "
            + "\"needs_you\": [{\"kind\": \"HOST_SETUP\", \"detail\": \"d\", \"at\": \"2026-12-10T13:41:00+00:00\"}]");
        SetStatus(repo, "T04", "\"status\": \"IN_PROGRESS\", \"phase\": \"PROVING\"");

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal((RunningKind.Running, "T04", TaskPhase.Proving), (lane.Running!.Kind, lane.Running.TaskId, lane.Running.Phase));
        Assert.Equal(BoardColumn.Testing, lane.Cards[3].Column);
    }

    /// <summary>Replaces a task's <c>status</c> in the fixture state, whatever the line breaks.</summary>
    private static void SetStatus(FixtureRepo repo, string taskId, string json)
    {
        var state = repo.PathOf(".kodemancer/state/012.json");
        var text = Regex.Replace(File.ReadAllText(state), $"(\"task_id\": \"{taskId}\",\\s*)\"status\": \"[A-Z_]+\"", "$1" + json.Replace("$", "$$", StringComparison.Ordinal));
        File.WriteAllText(state, text);
    }

    [Fact]
    public void Read_NoCap_SpendHasNoFraction()
    {
        using var repo = AppFixtures.Live();

        var spend = AppFixtures.Read(repo, AppFixtures.Options(cap: null)).Active!.Spend;

        Assert.Equal((4.68m, (decimal?)null, (double?)null), (spend.Usd, spend.CapUsd, spend.Fraction));
    }

    [Fact]
    public void Read_NothingApproved_NoLaneAndPlannedSpecsQueue()
    {
        using var repo = AppFixtures.Base();

        var snap = AppFixtures.Read(repo);

        Assert.Null(snap.Active);
        Assert.Equal([("011", QueueStatus.Approved), ("012", QueueStatus.AwaitingApproval), ("013", QueueStatus.Planning)],
            snap.Queue.Select(q => (q.SpecId, q.Status)));
        Assert.Empty(snap.NeedsYou);
    }

    [Fact]
    public void Read_GitRepositoryWithoutDeliveryFolder_IsTheEmptyProject()
    {
        using var repo = FixtureRepo.Build(FixtureRepo.SourcePath("tests/fixtures/app/invoicer"));
        Directory.Delete(repo.PathOf(".kodemancer"), recursive: true);

        var snap = AppFixtures.Read(repo);

        Assert.Equal(new ProjectSnapshot("invoicer", "main", false, null, [], [], [], []), snap with { Queue = [], Ideas = [], NeedsYou = [], Problems = [] });
        Assert.False(snap.HasDeliveryFolder);
    }

    [Fact]
    public void Read_NotAGitRepository_IsCodedError()
    {
        var dir = Directory.CreateTempSubdirectory("km-nogit-").FullName;
        try
        {
            var read = ProjectSnapshotReader.Read(dir, AppFixtures.Options());

            Assert.Equal(PresentationCodes.NotAGitRepository, read.Error.Code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Read_IntegrationCommitWithStateNotDone_IsDelivered()
    {
        using var repo = AppFixtures.Live();
        var state = repo.PathOf(".kodemancer/state/012.json");
        File.WriteAllText(state, File.ReadAllText(state).Replace("\"status\": \"DONE\"", "\"status\": \"INTEGRATING\", \"phase\": \"INTEGRATING\"", StringComparison.Ordinal));

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal([DTS.Integrating, DTS.Integrating], lane.Cards.Take(2).Select(c => c.Status));
        Assert.All(lane.Cards.Take(2), c => Assert.Equal(BoardColumn.Delivered, c.Column));
        Assert.Equal(2, lane.Delivered);
    }

    [Fact]
    public void Read_TaskWithDecisionsTakenAlone_CardCountsThem_M3_24()
    {
        using var repo = AppFixtures.Live();
        var store = new StateStore(new DeliveryPaths(repo.Root));
        var current = store.Load("012").Value;
        var at = DateTimeOffset.UnixEpoch;
        var decisions = new[] { AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, at, ["git push"]),
            AloneDecision.Of(DecisionKind.QuestionAnswered, AutonomyCodes.MostCarefulOption, at, ["keep the old format?"]) };
        var tasks = current.State!.Tasks.Select(t => t.TaskId == "T03" ? t with { DecidedAlone = decisions } : t).ToList();
        Assert.True(store.Save(current.State with { Tasks = tasks }, current.Hash).IsSuccess);

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal([0, 0, 2, 0, 0], lane.Cards.Select(c => c.DecidedAlone));
    }

    [Fact]
    public void Read_DoneOnDiskWithoutCommit_IsNotDeliveredAndReported()
    {
        using var repo = AppFixtures.Live();
        SetStatus(repo, "T04", "\"status\": \"DONE\"");

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal((DTS.Done, BoardColumn.Reviewing, (string?)null), (lane.Cards[3].Status, lane.Cards[3].Column, lane.Cards[3].Commit));
        Assert.Equal(2, lane.Delivered);
        Assert.Equal([PresentationCodes.DoneWithoutCommit], lane.Problems.Select(p => p.Code));
    }

    /// <summary>
    /// ci/M3-39 (the exit eval's "Continue was offered in a run that was never killed"): the run writes T03's host-setup wait and
    /// then lets its lock go between the reader's two looks. The lock is read first, so the lane waits for you; never a feature
    /// stopped with nothing waiting (Continue) for one read.
    /// </summary>
    [Fact]
    public void Read_RunEndsWaitingForYouDuringTheRead_LaneWaits_NoContinue()
    {
        using var repo = AppFixtures.Live();
        var ended = File.ReadAllText(FixtureRepo.SourcePath("tests/fixtures/app/invoicer-host-setup/files/.kodemancer/state/012.json"));
        var probe = new RunEndsProbe(() =>
        {
            repo.Write(".kodemancer/state/012.json", ended);
            File.Delete(repo.PathOf(".kodemancer/state/012.lock"));
        });

        var snap = AppFixtures.Read(repo, new SnapshotOptions { CapUsd = 15.00m, Probe = probe });

        Assert.Equal((RunningKind.WaitingForYou, "T03"), (snap.Active?.Running?.Kind, snap.Active?.Running?.TaskId));
        Assert.Contains(snap.NeedsYou, n => n is { SpecId: "012", TaskId: "T03", Kind: NeedsYouKind.HostSetup });
        Assert.False(Kodemancer.Presentation.Shell.RunView.ReadyToContinue(snap));
    }

    /// <summary>The first look at the lock is the moment the run ends: it writes its last state, lets the lock go, and is gone.</summary>
    private sealed class RunEndsProbe(Action end) : IProcessProbe
    {
        private bool _ended;

        public int CurrentPid => 1;

        public DateTimeOffset? StartTimeOf(int pid)
        {
            if (!_ended)
            {
                _ended = true;
                end();
            }
            return null;
        }
    }
}
