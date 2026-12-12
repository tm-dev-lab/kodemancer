using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking, BoardWhoIsWorkingFlyout): the live block on the card in flight and its "Building now" flyout.
/// Only while the run lock is live, on the running task, with no badge, and while the lane works (not paused, stopping or
/// waiting): a card not worked on has no block. The hosted run's events give the model, effort, skills and steps
/// (<see cref="LiveWork"/>); without them the state's own facts are shown. The clock ticks once a second only while a flyout
/// is open ("for 6 s", "so far"), and the block's step changes only on events.
/// </summary>
public sealed partial class BoardHostViewModel
{
    private static readonly TimeSpan WorkingTick = TimeSpan.FromSeconds(1);
    private readonly TimeProvider _time;
    private readonly IUiDispatcher? _dispatcher;
    private readonly LiveWork _live;
    private LaneView? _workingLane;
    private ITimer? _workingTimer;
    private bool _disposed;

    /// <summary>The time zone of the flyout's times; the computer's own by default (tests set one).</summary>
    public TimeZoneInfo WorkingZone { get; set; } = TimeZoneInfo.Local;

    /// <summary>A hosted run's event: a session started, a step began, the app proves the task.</summary>
    private void OnWorking(DeliveryEvent delivery)
    {
        if (_live.Apply(delivery))
            ApplyWorking();
    }

    private void UseWorkingLane(LaneView? lane)
    {
        if (lane?.SpecId != _workingLane?.SpecId && _workingLane is not null && lane is not null)
            _live.Clear(); // another feature: the old sessions are gone
        _workingLane = lane;
        ApplyWorking();
    }

    /// <summary>Lays who is working over the lane's cards (each card's block, or none).</summary>
    private void ApplyWorking()
    {
        foreach (var card in Lane.Cards)
            card.ShowWorking(Block(card));
        SyncWorkingClock();
    }

    private WorkingBlock? Block(CardViewModel card)
    {
        if (_workingLane is not { } lane || !Lane.HasLane || Lane.Display.SpecId != lane.SpecId || Lane.Display.Stopped)
            return null;
        if (Lane.Display.RunningTone != RunningTone.Working || lane.Running is not { Kind: RunningKind.Running, TaskId: { } id } || id != card.Key)
            return null;
        if (lane.Cards.FirstOrDefault(c => c.TaskId == id) is not { Badge: CardBadge.None } task)
            return null;
        var live = _live.For(lane.SpecId, id);
        var model = live?.Model ?? task.Model;
        var unpriced = model is not null && lane.Unpriced.Any(u => u.Model == model);
        return WorkingDisplay.For(task, live, card.Display.Spend, unpriced, _time.GetUtcNow(), WorkingZone);
    }

    /// <summary>"Open the log": the task's log folder in File Explorer; says so in the flyout when no log was written yet.</summary>
    public void OpenWorkingLog(string taskId)
    {
        if (Lane.Cards.FirstOrDefault(c => c.Key == taskId) is not { } card)
            return;
        var folder = card.Working?.LogFolder;
        card.LogMissing = folder is null || !Directory.Exists(folder);
        if (!card.LogMissing)
            _launcher.OpenFolder(folder!);
    }

    /// <summary>The clock runs only while a flyout is open on a card someone works on.</summary>
    private void SyncWorkingClock()
    {
        var open = !_disposed && Lane.Cards.Any(c => c.WorkingOpen && c.HasWorking);
        if (open && _workingTimer is null && _dispatcher is { } dispatcher)
            _workingTimer = _time.CreateTimer(_ => dispatcher.Post(TickWorking), null, WorkingTick, WorkingTick);
        else if (!open && _workingTimer is not null)
        {
            _workingTimer.Dispose();
            _workingTimer = null;
        }
    }

    /// <summary>One second passed with a flyout open: its counters move (the block itself stays as it is).</summary>
    public void TickWorking()
    {
        foreach (var card in Lane.Cards.Where(c => c.WorkingOpen))
            card.ShowWorking(Block(card));
        SyncWorkingClock();
    }

    /// <summary>Stops the flyout's clock (the window closed).</summary>
    public void Dispose()
    {
        _disposed = true; // review N4: a tick posted before this never starts the clock again
        _workingTimer?.Dispose();
        _workingTimer = null;
    }
}
