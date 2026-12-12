using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-24 UI part B on the Board (gap3): the paused banner with its Resume, the 80% notice in the lane (the Board only; the
/// amber chip bar is the warning elsewhere, no toast) with "Raise the limit" and "Got it", and "Stopped, waits for you" for the
/// features an Autonomous run parked. Nothing here is a Needs-you item of its own: a pause is the user's act, and a stopped
/// feature's wait is already in the snapshot's Needs-you list.
/// </summary>
public sealed partial class BoardHostViewModel
{
    private readonly Action _resume;
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _engineWarned = new(StringComparer.Ordinal);
    private LaneView? _active;

    /// <summary>The raise-the-limit flyout, shared by the notice and the stopped rows (one open at a time).</summary>
    public RaiseLimitViewModel Raise { get; }

    /// <summary>The paused banner (gap3/Paused): the Pause is on and nothing runs any more; its Resume is the view's one primary.</summary>
    [ObservableProperty]
    public partial bool ShowPaused { get; private set; }

    /// <summary>The 80% notice for the active feature; null when there is none or it was closed for this limit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeWord), nameof(NoticeCanRaise))]
    public partial SpendNotice? Notice { get; private set; }

    /// <summary>Review F-02: the notice offers "Raise the limit" only when a raise can change the limit in force.</summary>
    public bool NoticeCanRaise => Notice?.CanRaise == true;

    /// <summary>"Stopped, waits for you" (gap3/Parked), in spec order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasParked), nameof(ParkedWord))]
    public partial IReadOnlyList<ParkedRow> Parked { get; private set; } = [];

    public bool HasParked => Parked.Count > 0;

    /// <summary>Pause or Resume could not be saved (no frame): a plain line on the Board, the code beside; null otherwise.</summary>
    [ObservableProperty]
    public partial PresentationError? PauseProblem { get; private set; }

    [ObservableProperty]
    public partial string PauseProblemText { get; private set; } = string.Empty;

    /// <summary>The shell's one Pause reports a failed save here (null clears it).</summary>
    public void PauseFailed(string? words, PresentationError? error)
    {
        PauseProblemText = words ?? string.Empty;
        PauseProblem = error;
    }

    /// <summary>The harness's word for the notice (scene report): <c>spend-80</c> while shown, else empty. Not shown.</summary>
    public string NoticeWord => Notice is null ? string.Empty : "spend-80";

    /// <summary>The harness's word for the stopped rows: their keys (<c>012</c>), else empty. Not shown.</summary>
    public string ParkedWord => string.Join(',', Parked.Select(p => p.Key));

    /// <summary>
    /// M3-22d (gap4/BoardStopped): the stopped feature the lane shows, as its row (the lane's one action is the row's); null while
    /// the lane is an active feature's or there is none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStoppedAction), nameof(StoppedActionText), nameof(StoppedActionName), nameof(StoppedActionRaises))]
    public partial ParkedRow? StoppedLane { get; private set; }

    public bool HasStoppedAction => StoppedLane is { HasAction: true };

    /// <summary>"See what's stuck" (gap4), or the row's other action: "Raise the limit", "Set up your computer".</summary>
    public string StoppedActionText => StoppedLane?.Action ?? string.Empty;

    public string StoppedActionName => StoppedLane is { Action: not null } row ? row.ActionName : string.Empty;

    /// <summary>The stopped lane's action opens the raise flyout (the view shows it at the button) rather than a page.</summary>
    public bool StoppedActionRaises => StoppedLane is { Tone: ParkedTone.Budget };

    private void ApplyAutonomy(ProjectSnapshot? snapshot, LaneView? active, ParkedFeature? stopped = null)
    {
        _active = active;
        ShowPaused = snapshot is { Paused: true } && active?.Running?.Kind != RunningKind.Running;
        // Only a real change replaces the rows: a reload rebuilds equal records, and new rows would drop an open flyout's anchor.
        // M3-22d: the feature on the stopped lane is not a row too (one "See what's stuck").
        var parked = snapshot is null ? [] : AutonomyDisplay.Parked(snapshot.Parked.Where(p => !ReferenceEquals(p, stopped)).ToList());
        if (!parked.SequenceEqual(Parked))
            Parked = parked;
        var row = stopped is null ? null : AutonomyDisplay.Row(stopped);
        if (row != StoppedLane)
            StoppedLane = row;
        ShowNotice();
    }

    /// <summary>M3-22d: the stopped lane's action, the same act as its row's would be.</summary>
    [RelayCommand]
    private void StoppedAction()
    {
        if (StoppedLane is not { } row)
            return;
        if (row.Tone == ParkedTone.Budget)
            RaiseStopped(row);
        else
            SeeStuck(row);
    }

    private void ShowNotice()
    {
        var limit = _active is { } lane && _engineWarned.TryGetValue(lane.SpecId, out var warned) ? warned : (decimal?)null;
        var notice = _active is null ? null : AutonomyDisplay.Notice(_active, limit);
        Notice = notice is not null && !_dismissed.Contains(notice.Key) ? notice : null;
    }

    /// <summary>
    /// A delivery event of a run the app hosts (M3-07's session, once the shell owns one): the engine's <c>spend_limit_80</c> shows
    /// the notice at once, ahead of the next reload, on the same path as the snapshot's reading of the same rule.
    /// </summary>
    public void OnDelivery(DeliveryEvent delivery)
    {
        OnWorking(delivery); // M3-22j
        if (delivery is not SpendLimitWarning warning)
            return;
        _engineWarned[warning.SpecId] = warning.LimitUsd;
        ShowNotice();
    }

    /// <summary>"Got it" and ×: closes the notice for this feature and limit (the engine warns once per run).</summary>
    [RelayCommand]
    private void DismissNotice()
    {
        if (Notice is { } notice)
            _dismissed.Add(notice.Key);
        Notice = null;
    }

    /// <summary>The banner's Resume: the same act as the title bar's (owner: one Pause for everything).</summary>
    [RelayCommand]
    private void Resume() => _resume();

    /// <summary>The notice's "Raise the limit": the flyout for the feature being built.</summary>
    [RelayCommand]
    private void RaiseActive()
    {
        if (_root is null || !Lane.HasLane || Lane.Display.Autonomous is false || Lane.Display.Raise is not { } raise)
            return;
        var display = Lane.Display;
        Raise.Open(_root, display.SpecId, display.Title, display.SpentUsd, raise, stopped: false, waitingTask: null);
    }

    /// <summary>M3-10: Needs you, on the first item of a feature (a stopped row's "See what's stuck"); set by the shell.</summary>
    public Action<string>? OpenNeedsYou { get; set; }

    /// <summary>M3-11: the host-setup page of a feature's waiting step; set by the shell.</summary>
    public Action<string>? OpenHostSetup { get; set; }

    /// <summary>M3-10: a stopped row's "See what's stuck": the feature's item in Needs you; (M3-11) "Set up your computer": its page.</summary>
    [RelayCommand]
    private void SeeStuck(ParkedRow? row)
    {
        if (row is not { ActionEnabled: true, Tone: not ParkedTone.Budget })
            return;
        if (row.OpensSetup)
            OpenHostSetup?.Invoke(row.Key);
        else
            OpenNeedsYou?.Invoke(row.Key);
    }

    /// <summary>A stopped row's "Raise the limit": the flyout for that feature; "Raise to $X and continue" also answers its wait.</summary>
    [RelayCommand]
    private void RaiseStopped(ParkedRow? row)
    {
        if (_root is null || row is not { ActionEnabled: true, Raise: { } raise })
            return;
        Raise.Open(_root, row.Key, row.Title, row.SpentUsd, raise, stopped: true, row.WaitingTask);
    }
}
