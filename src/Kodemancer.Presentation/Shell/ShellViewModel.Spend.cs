using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Watch;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-09: live cost. The open project's <see cref="LiveSpendFeed"/> tails the active feature's spend log; each new read is
/// laid over the snapshot's lane (<see cref="SpendOverlay"/>) before anything is drawn, so the title-bar chip, the lane's
/// spend, the cards, the 80% notice and the budget escalation in Needs you all show the same live numbers.
/// </summary>
public sealed partial class ShellViewModel
{
    private LiveSpendFeed? _spend;
    private LiveSpend? _live;

    /// <summary>The Board snapshots read so far, and how many there were at the tail's last good read.</summary>
    private int _snapshots, _snapshotsAtGoodRead;

    /// <summary>The lane as read (before the live figures) and the lane last drawn from it, to re-show without re-laying.</summary>
    private LaneView? _laneRead, _laneShown;

    private void OpenSpend(string root, int generation)
    {
        CloseSpend();
        var feed = _services.SpendFeeds(root, _services.Time);
        _spend = feed;
        feed.Changed += live => _services.Dispatcher.Post(() =>
        {
            // A read of another open, or one overtaken by a later read, draws nothing.
            if (generation != _openGeneration || !ReferenceEquals(feed, _spend) || (_live is { } seen && live.Version <= seen.Version))
                return;
            _live = live;
            if (live.Error is null)
                _snapshotsAtGoodRead = _snapshots;
            if (Project is { } project)
                Show(project);
        });
    }

    /// <summary>Starts the spend feed's watch off the UI thread, as the Board's feed starts.</summary>
    private Task StartSpendAsync(int generation)
    {
        if (generation != _openGeneration || _spend is not { } feed)
            return Task.CompletedTask;
        // A watch that cannot start is not fatal: the hosted run's events and each Board snapshot still poke a read.
        return Task.Run(() => _ = feed.Start());
    }

    private void CloseSpend()
    {
        _spend?.Dispose();
        _spend = null;
        _live = null;
        _laneRead = _laneShown = null;
    }

    /// <summary>
    /// A Board read arrived (counted before it is drawn: see <see cref="WithLiveSpend"/>). Only a fresh read whose own spend
    /// log read succeeded counts as newer figures: a failed reload keeps the older snapshot, and a lane whose log could not be
    /// read carries $0, so neither may replace the tail's last good totals.
    /// </summary>
    private void SeeSpendSnapshot(string root, BoardState state)
    {
        if (state.Error is not null || state.Snapshot is not { } snapshot)
            return;
        if (snapshot.Active is { } lane
            && lane.Problems.Any(p => string.Equals(p.File, new Core.Delivery.DeliveryPaths(root).SpendFile(lane.SpecId), StringComparison.OrdinalIgnoreCase)))
            return;
        _snapshots++;
    }

    /// <summary>
    /// A Board snapshot was read: the feed follows the feature it names (none: it stops reading) and reads again, so a run of
    /// the command line keeps updating without a file watch. A snapshot read after the tail's last good read is newer than
    /// that read's totals: while the tail fails, the snapshot's figures are drawn, not the stale totals.
    /// </summary>
    private void FollowSpend(ProjectSnapshot? snapshot)
    {
        if (snapshot is null)
            return;
        _spend?.Follow(snapshot.Active?.SpecId);
        _spend?.Poke();
    }

    /// <summary>A hosted run's delivery event; a logged model call reads the spend log at once.</summary>
    public void OnSpendEvent(DeliveryEvent e)
    {
        if (e is SpendAppended)
            _spend?.Poke();
    }

    /// <summary>
    /// The live spend over the active lane, when it is the feature the feed reads. Always laid over the lane as read, never over
    /// a lane already drawn (a re-show neither stacks the read error nor keeps figures the tail no longer vouches for). A failed
    /// read never replaces figures it does not have: with no good read since the snapshot, the snapshot's figures and models
    /// with no price are drawn, and why the log could not be read is a lane problem, never dropped.
    /// </summary>
    private ProjectView? WithLiveSpend(ProjectView? project)
    {
        if (project?.Snapshot is not { Active: { } shown } snapshot)
        {
            _laneRead = _laneShown = null;
            return project;
        }
        var lane = ReferenceEquals(shown, _laneShown) && _laneRead is not null ? _laneRead : shown;
        _laneRead = lane;
        var active = lane;
        if (_live is { } live && live.SpecId == lane.SpecId)
        {
            var figures = live.Error is null || _snapshots == _snapshotsAtGoodRead ? live.Summary : null;
            if (figures is not null)
                active = SpendOverlay.Apply(lane, figures, live.Unpriced);
            if (live.Error is { } error)
                active = active with { Problems = [.. active.Problems, new SpecProblem(lane.SpecId, new Core.Delivery.DeliveryPaths(project.Root).SpendFile(lane.SpecId), error.Code, error.Detail)] };
        }
        _laneShown = active;
        return ReferenceEquals(active, shown) ? project : project with { Snapshot = snapshot with { Active = active } };
    }
}
