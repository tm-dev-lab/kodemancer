using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-37 review F-02: waits an earlier version left that wait for no one now. The lane reads Stopped, Continue starts the run
/// that resolves them, and Needs you never lists them.
/// </summary>
public sealed partial class ShellRunsTests
{
    [Fact]
    public async Task OpenProject_OldSupervisedAcceptanceWait_NoNeedsYouItem_ContinueDeliversIt_M3_37()
    {
        _box.Approve("021");
        var crashed = 0;
        _box.CrashPoint = p =>
        {
            if (p == RunnerCrashPoints.AfterReviewPersisted && Interlocked.Increment(ref crashed) == 1)
                throw new InvalidOperationException("killed after the first review");
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _box.CliDeliver("021"));
        var waiting = ToOldAcceptanceWait("021");

        var shell = Shell();
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue, "Continue offered for the old acceptance wait");

        var snapshot = shell.Project!.Snapshot!;
        Assert.DoesNotContain(snapshot.NeedsYou, i => i.SpecId == "021");
        Assert.DoesNotContain(NeedsYouList.Build(snapshot, []), i => i.Item?.SpecId == "021");
        var card = snapshot.Active!.Cards.Single(c => c.TaskId == waiting);
        Assert.Equal((DeliveryTaskStatus.Approved, CardBadge.None, (NeedsYouKind?)null), (card.Status, card.Badge, card.WaitingFor));
        Assert.NotEqual(RunningKind.WaitingForYou, snapshot.Active.Running?.Kind);

        shell.Board.ContinueCommand.Execute(null);
        await Settle(() => Ended(shell, "021"), "021 delivered after Continue");

        var done = _box.State("021").Tasks.Single(t => t.TaskId == waiting);
        Assert.Equal((DeliveryTaskStatus.Done, (string?)null), (done.Status, done.AcceptedSha)); // nobody accepted it
    }

    [Fact]
    public void Snapshot_FinalFixProposed_NoNeedsYouItem_LaneReadyToContinue_M3_37()
    {
        using var repo = AppFixtures.FinalFixProposed();
        var snapshot = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var spec = snapshot.Active!.SpecId;
        Assert.DoesNotContain(snapshot.NeedsYou, i => i.TaskId is null && i.SpecId == spec);
        Assert.DoesNotContain(NeedsYouList.Build(snapshot, []), i => i.Item is { TaskId: null } item && item.SpecId == spec);
        Assert.NotEqual(RunningKind.WaitingForYou, snapshot.Active!.Running?.Kind);
        Assert.True(RunView.ReadyToContinue(snapshot)); // Continue starts the run that confirms the fix itself
    }

    /// <summary>The first APPROVED task turned into the acceptance wait Supervised wrote before it left v1; returns its id.</summary>
    private string ToOldAcceptanceWait(string spec)
    {
        var store = new StateStore(_box.Paths);
        var loaded = store.Load(spec).Value;
        var state = loaded.State!;
        var id = state.Tasks.First(t => t.Status == DeliveryTaskStatus.Approved).TaskId;
        var tasks = state.Tasks.Select(t => t.TaskId != id ? t : t with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.Approved,
            NeedsYou = [new NeedsYouRecord(NeedsYouKind.Acceptance, "awaiting_acceptance: Supervised: the delivery waits for the human", DateTimeOffset.UnixEpoch)],
        }).ToList();
        Assert.True(store.Save(state with { Tasks = tasks }, loaded.Hash).IsSuccess);
        return id;
    }
}
