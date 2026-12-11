using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the Needs-you panels use from outside, so tests swap each for a fake.</summary>
public sealed record NeedsYouServices(TimeProvider Time, IUiDispatcher Dispatcher, IClipboard Clipboard, ILauncher Launcher,
    ResolveApproval Resolve, AnswerWait Answer, ContinueWait Continue);

/// <summary>
/// M3-10: everything that waits for the human, one list for the whole shell (gap1/NeedsYou): the page's list and its selected
/// panel, the panel under the Board's lane (the first item of the feature on the lane), the navigation card's lines and count.
/// Built from the snapshot and the hosted run's live approvals on every change (<see cref="NeedsYouList"/>); rows and panels are
/// kept by key, so a reload never resets a note being typed or a panel being answered. A new item after the first read of a
/// project is announced once (<see cref="Announcement"/>, an assertive live region); the wait times tick each second without
/// announcing anything. A panel being answered, and an answered one for a moment with its outcome (Confirm), keeps its place in
/// the page and under the lane whatever order the item's leaving and the answer's end arrive in (review F-01: the broker
/// publishes the resolution before <c>Resolve</c> returns).
/// </summary>
public sealed partial class NeedsYouViewModel : ObservableObject, IDisposable
{
    /// <summary>How long an answered panel shows its outcome before it leaves (Confirm 240 ms, then a beat to read it).</summary>
    public static readonly TimeSpan ResolvedLinger = TimeSpan.FromMilliseconds(1500);

    private readonly NeedsYouServices _services;
    private readonly Dictionary<string, WaitRowViewModel> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> _panels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _resolvedAt = new(StringComparer.Ordinal);
    private readonly HashSet<string> _answering = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private IReadOnlyList<WaitItem> _items = [];
    private ProjectView? _project;
    private IReadOnlyList<LiveApproval> _approvals = [];
    private string? _root;
    private bool _primed;
    private ITimer? _ticker;
    private ITimer? _linger;
    private bool _disposed;

    public NeedsYouViewModel(NeedsYouServices services) => _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>The page's rows, in the page's order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<WaitRowViewModel> Rows { get; private set; } = [];

    /// <summary>Planner questions: listed with "Answer", never counted (owner, M3-00b).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuestions), nameof(IsEmpty))]
    public partial IReadOnlyList<PlanQuestionsRow> Questions { get; private set; } = [];

    public bool HasQuestions => Questions.Count > 0;

    /// <summary>Nothing waits, no planner asks and no answered panel is still showing its outcome: the page's empty state.</summary>
    public bool IsEmpty => Rows.Count == 0 && Questions.Count == 0 && Page.Item is null;

    /// <summary>"4 things are waiting for you".</summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = NeedsYouText.Waiting(0);

    /// <summary>The waiting items in the page's order: the one source of the badge, the card, the Board header and the rows.</summary>
    public IReadOnlyList<WaitItem> Items => _items;

    /// <summary>The count on the badge (planner questions excluded).</summary>
    [ObservableProperty]
    public partial int Count { get; private set; }

    /// <summary>The navigation card's lines, at most three (gap1/NeedsYou).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<NavLine> NavLines { get; private set; } = [];

    /// <summary>The panel beside the list (the selected row's).</summary>
    public WaitPanelViewModel Page { get; } = new();

    /// <summary>The panel under the Board's lane: the first item of the feature on the lane.</summary>
    public WaitPanelViewModel Lane { get; } = new();

    /// <summary>The last new item, in words, for the assertive live region; set only when a new item really arrived.</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>A new item arrived (after the project's first read): the view raises its live region once.</summary>
    public event Action<string>? Arrived;

    /// <summary>An answer went through (an approval resolved, a wait answered, a limit raised): the shell starts what can run.</summary>
    public event Action? Answered;

    /// <summary>"Answer" on a planner's questions: the feature's plan in Conversation; set by the shell.</summary>
    public Action<string>? OpenQuestions { get; set; }

    /// <summary>
    /// A held feature's choices (the spec and the option: the report, the final check, M3-33's Plan the fix, Check again or
    /// Settings, <see cref="DecisionPanelViewModel"/>'s page options); set by the shell.
    /// </summary>
    public Action<string, string>? OpenHeld { get; set; }

    /// <summary>M3-38: "Add your name and email": the feature's Delivery page with the form.</summary>
    public Action<string>? OpenIdentity { get; set; }

    /// <summary>M3-11: "Set up your computer" on a host-setup panel: the item's own page; set by the shell.</summary>
    public Action<string>? OpenHostSetup { get; set; }

    /// <summary>The harness's word for the page: <c>empty</c> or the selected panel's kind.</summary>
    public string Word => IsEmpty ? "empty" : Page.Word.Length > 0 ? Page.Word : "list";

    /// <summary>The shell's state changed: the list, the panels and the count follow.</summary>
    public void Apply(ProjectView? project, IReadOnlyList<LiveApproval> approvals)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        if (_disposed)
            return;
        if (project?.Root != _root)
            Reset(project?.Root);
        _project = project;
        _approvals = approvals;
        Rebuild();
    }

    private void Reset(string? root)
    {
        _root = root;
        _primed = false;
        _known.Clear();
        _rows.Clear();
        _panels.Clear();
        _resolvedAt.Clear();
        _answering.Clear();
        Announcement = string.Empty;
    }

    private void Rebuild()
    {
        if (_disposed)
            return; // a linger timer's post after the window closed
        // The last good read, as the Board draws it (a failed reload keeps it), so the badge, the card and the lane agree.
        var snapshot = _project?.Phase == ProjectPhase.Opening ? null : _project?.Snapshot;
        var now = _services.Time.GetUtcNow();
        _items = NeedsYouList.Build(snapshot, snapshot is null ? [] : _approvals);
        var keys = _items.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        AnnounceNew(snapshot is not null);
        foreach (var gone in _rows.Keys.Where(k => !keys.Contains(k)).ToList())
            _rows.Remove(gone);
        foreach (var gone in _panels.Keys.Where(k => !keys.Contains(k) && !Held(k, now)).ToList())
        {
            _panels.Remove(gone);
            _resolvedAt.Remove(gone);
        }
        var rows = _items.Select(item =>
        {
            if (!_rows.TryGetValue(item.Key, out var row))
                _rows[item.Key] = row = new WaitRowViewModel(item);
            row.Update(item, now);
            return row;
        }).ToList();
        if (!rows.Select(r => r.Key).SequenceEqual(Rows.Select(r => r.Key), StringComparer.Ordinal))
            Rows = rows;
        Questions = NeedsYouList.Questions(snapshot);
        Count = _items.Count;
        Subtitle = NeedsYouText.Waiting(Count);
        var nav = _items.Take(3).Select(i => new NavLine(i.Kind, i.Nav)).ToList();
        if (!nav.SequenceEqual(NavLines))
            NavLines = nav;
        ShowPage(Page.Item?.Key is { } selected && (keys.Contains(selected) || Held(selected, now)) ? selected
            : _items.Count > 0 ? _items[0].Key : null);
        ShowLane(now);
        SyncTicker();
        LingerAgain(now);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Word));
    }

    /// <summary>
    /// New keys after the project's first read are announced once; the first read itself announces nothing. A key whose item
    /// left a read is forgotten, so the same item coming back is announced again; nothing is forgotten without a read (a
    /// failed reload shows no list, and must not announce everything again when it recovers).
    /// </summary>
    private void AnnounceNew(bool read)
    {
        if (!read)
            return;
        _known.IntersectWith(_items.Select(i => i.Key));
        var fresh = _items.Where(i => !_known.Contains(i.Key)).ToList();
        foreach (var item in fresh)
            _known.Add(item.Key);
        if (_primed && fresh.Count > 0)
        {
            Announcement = NeedsYouText.Arrived(fresh[0].Title);
            Arrived?.Invoke(Announcement);
        }
        _primed = true;
    }

    /// <summary>Shows the row's panel beside the list (a row's click, Ctrl+4 on the first, "See what's stuck").</summary>
    [RelayCommand]
    public void Select(string? key)
    {
        if (key is null || _items.All(i => i.Key != key))
            return;
        ShowPage(key);
        OnPropertyChanged(nameof(Word));
    }

    /// <summary>"See what's stuck" on a stopped feature: its first item.</summary>
    public void SelectFeature(string specId)
    {
        if (_items.FirstOrDefault(i => i.SpecId == specId) is { } item)
            Select(item.Key);
    }

    [RelayCommand]
    private void AnswerQuestions(string? specId)
    {
        if (specId is not null)
            OpenQuestions?.Invoke(specId);
    }

    private void ShowPage(string? key)
    {
        var item = key is null ? null : _items.FirstOrDefault(i => i.Key == key) ?? (Page.Item?.Key == key ? Page.Item : null);
        Page.Show(item, item is null ? null : PanelFor(item));
        foreach (var row in _rows.Values)
            row.IsSelected = row.Key == key;
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>The lane's panel: the one being answered or showing its outcome stays; otherwise the feature's first item.</summary>
    private void ShowLane(DateTimeOffset now)
    {
        var held = Lane.Item is { } shown && Held(shown.Key, now) ? _items.FirstOrDefault(i => i.Key == shown.Key) ?? shown : null;
        var item = held ?? _items.FirstOrDefault(i => i.OnLane);
        Lane.Show(item, item is null ? null : PanelFor(item));
    }

    /// <summary>M3-13: the panel of a feature's proposed final fix, the very one this list shows (one flow); null when none waits.</summary>
    public DecisionPanelViewModel? FinalFixPanel(string specId) =>
        _items.FirstOrDefault(i => i.SpecId == specId && i.Item?.Code == Core.Delivery.Runner.RunnerCodes.FinalFixProposed) is { } item
            ? PanelFor(item) as DecisionPanelViewModel : null;

    private object PanelFor(WaitItem item)
    {
        if (_panels.TryGetValue(item.Key, out var panel))
        {
            (panel as BudgetPanelViewModel)?.Follow(item.Lane); // M3-09: the live numbers feed the escalation
            return panel;
        }
        var root = _project?.Root ?? string.Empty;
        object made = item.Kind switch
        {
            WaitKind.Command or WaitKind.ProtectedFile when item.Approval is { } live =>
                Hook(new ApprovalPanelViewModel(live, TaskTitle(item), _services.Resolve, _services.Clipboard, _services.Time.GetUtcNow())),
            WaitKind.Budget => Hook(new BudgetPanelViewModel(item, root, new RaiseLimitViewModel(_services.Time, _services.Continue))),
            _ => Hook(new DecisionPanelViewModel(item, root, _services.Answer, _services.Launcher) { OpenSetup = key => OpenHostSetup?.Invoke(key) }),
        };
        _panels[item.Key] = made;
        return made;
    }

    /// <summary>The task's title for "Asked by the AI working on …", from the lane's card.</summary>
    private static string? TaskTitle(WaitItem item) =>
        item.Lane?.Cards.FirstOrDefault(c => c.TaskId == item.TaskId)?.Title ?? item.Item?.Facts?.TaskTitle;

    private ApprovalPanelViewModel Hook(ApprovalPanelViewModel panel)
    {
        panel.AnswerStarted += p => Started(p.Key, p);
        panel.Resolved += p => Settled(p.Key, p, answered: true);
        panel.AnswerFailed += p => Settled(p.Key, p, answered: false);
        return panel;
    }

    private DecisionPanelViewModel Hook(DecisionPanelViewModel panel)
    {
        panel.AnswerStarted += p => Started(p.Key, p);
        panel.Answered += p => Settled(p.Key, p, answered: true);
        panel.AnswerFailed += p => Settled(p.Key, p, answered: false);
        panel.OpenPage += (spec, option) =>
        {
            if (option == DecisionPanelViewModel.AddIdentityOption)
                OpenIdentity?.Invoke(spec);
            else
                OpenHeld?.Invoke(spec, option);
        };
        return panel;
    }

    private BudgetPanelViewModel Hook(BudgetPanelViewModel panel)
    {
        panel.Answered += p => Settled(p.Key, p, answered: true); // the raise is written on the UI thread: nothing interleaves
        return panel;
    }

    /// <summary>Review F-01: an answer started; the panel keeps its place in the page and under the lane until it settles.</summary>
    private void Started(string key, object panel)
    {
        if (Current(key, panel))
            _answering.Add(key);
    }

    /// <summary>
    /// The answer settled. Answered: the panel keeps its outcome for <see cref="ResolvedLinger"/>, then the list moves on and
    /// the shell starts what can run. Failed: the panel keeps its problem as long, then stays only if its item still waits.
    /// A panel of a project no longer shown (switched while it answered) changes nothing here.
    /// </summary>
    private void Settled(string key, object panel, bool answered)
    {
        if (!Current(key, panel))
            return;
        _answering.Remove(key);
        _resolvedAt[key] = _services.Time.GetUtcNow();
        _linger?.Dispose();
        _linger = _services.Time.CreateTimer(_ => _services.Dispatcher.Post(Rebuild), null, ResolvedLinger, Timeout.InfiniteTimeSpan);
        if (answered)
            Answered?.Invoke();
    }

    /// <summary>
    /// M3-18 (surprise): a system timer counts whole milliseconds and can fire a hair before the clock says the linger is over;
    /// the rebuild then still holds the answered panel, and with nothing else posted it stayed under the lane for good (the next
    /// item, a host setup, never showed). While an outcome still lingers by the clock, the rebuild is armed again for the rest.
    /// </summary>
    private void LingerAgain(DateTimeOffset now)
    {
        var left = _resolvedAt.Values.Select(at => at + ResolvedLinger - now).Where(d => d > TimeSpan.Zero).ToList();
        if (left.Count == 0)
            return;
        _linger?.Dispose();
        _linger = _services.Time.CreateTimer(_ => _services.Dispatcher.Post(Rebuild), null, left.Min(), Timeout.InfiniteTimeSpan);
    }

    private bool Current(string key, object panel) => !_disposed && _panels.TryGetValue(key, out var shown) && ReferenceEquals(shown, panel);

    /// <summary>Being answered, or answered less than <see cref="ResolvedLinger"/> ago: the panel stays where it is.</summary>
    private bool Held(string key, DateTimeOffset now) =>
        _answering.Contains(key) || (_resolvedAt.TryGetValue(key, out var at) && now - at < ResolvedLinger);

    /// <summary>One tick a second while something shows a wait time; none otherwise.</summary>
    private void SyncTicker()
    {
        var needed = _items.Any(i => i.Since is not null);
        if (needed && _ticker is null)
            _ticker = _services.Time.CreateTimer(_ => _services.Dispatcher.Post(Tick), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        else if (!needed && _ticker is not null)
        {
            _ticker.Dispose();
            _ticker = null;
        }
    }

    /// <summary>The wait times move on; nothing else changes, and nothing is announced.</summary>
    public void Tick()
    {
        if (_disposed)
            return;
        var now = _services.Time.GetUtcNow();
        foreach (var item in _items)
        {
            if (_rows.TryGetValue(item.Key, out var row))
                row.Update(item, now);
            if (_panels.TryGetValue(item.Key, out var panel) && panel is ApprovalPanelViewModel approval)
                approval.Tick(now);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _ticker?.Dispose();
        _linger?.Dispose();
    }
}
