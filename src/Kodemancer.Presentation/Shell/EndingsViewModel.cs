using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the endings use from outside, so tests swap each for a fake.</summary>
/// <param name="Read">The feature's facts after its ending (root, spec id), off the UI thread; null when they cannot be read.</param>
public sealed record EndingDeps(IUiDispatcher Dispatcher, TimeProvider Time, IWindowActivity Window, ISystemNotices Notices,
    Func<string, string, FinishFacts?> Read);

/// <summary>
/// M3-22h (gap5/DeliveredTransition, DeliveredBanner, DeliveredToasts): what the app does when a feature's run ends. On the
/// Board, with the window in front and the person idle, a delivered feature's Final report opens by itself after a 600 ms hold
/// (the panel says "Feature delivered" meanwhile, and Narrator hears it once); idleness is checked again when the hold ends.
/// Otherwise the banner shows at the top of the page, until it is dismissed or opened (only the latest ending shows). When the
/// window is not in front, one Windows notification per ending as well. A gap or a hold on the Board shows no banner there
/// (the lane's panel says it); it shows on the next page. A notification's click acts only for the project that sent it. Nothing else opens by
/// itself. The rules are <see cref="EndingDisplay"/>'s; the app reports the window's activity and shows the notification.
/// </summary>
public sealed partial class EndingsViewModel(EndingDeps deps) : ObservableObject, IDisposable
{
    private readonly EndingDeps _deps = deps ?? throw new ArgumentNullException(nameof(deps));
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);

    // Review F-02: the notification arguments sent for the open project; a click on any other (another project's) opens nothing.
    private readonly HashSet<string> _sent = new(StringComparer.Ordinal);
    private EndingBanner? _offBoard;
    private ITimer? _hold;
    private int _generation;

    /// <summary>The open project's folder; endings of another project (or none) are not shown.</summary>
    public string? Root { get; private set; }

    /// <summary>The page in front (the shell's).</summary>
    public Func<ShellPage> Page { get; set; } = () => ShellPage.Board;

    /// <summary>A dialog or the New feature flyout is open: the person is in the middle of something.</summary>
    public Func<bool> Busy { get; set; } = () => false;

    /// <summary>Opens a page on a feature (the shell's Final report, Final check or Delivery).</summary>
    public Action<ShellPage, string>? Open { get; set; }

    /// <summary>The feature's title when its facts could not be read (the snapshot's lane, line or last delivered).</summary>
    public Func<string, string?> TitleOf { get; set; } = _ => null;

    /// <summary>DeliveredTransition: the Board's panel says "Feature delivered" during the hold, and its lane stays.</summary>
    public Action<string>? Delivered { get; set; }

    /// <summary>The hold ended (the report opened, the banner took over, or it was cancelled): the Board shows the state again.</summary>
    public Action? Released { get; set; }

    /// <summary>The banner at the top of the page; null when none shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanner), nameof(Word))]
    public partial EndingBanner? Banner { get; private set; }

    public bool HasBanner => Banner is not null;

    /// <summary>"Online shop for robot dog parts is delivered.": said once on the Board before the report opens; empty otherwise.</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>The harness's word (not shown): <c>ending:none</c>, <c>ending:delivered</c>, <c>:gap</c>, <c>:held</c>, <c>:waits</c>.</summary>
    public string Word => "ending:" + (Banner is { } b ? EndingDisplay.Word(b.Ending) : "none");

    /// <summary>How many notifications were sent (the scene report's count; never more than one per ending).</summary>
    public int NoticesSent { get; private set; }

    /// <summary>The shell's project: another project clears the banner and any report waiting to open.</summary>
    public void Follow(string? root)
    {
        if (string.Equals(root, Root, StringComparison.Ordinal))
            return;
        Root = root;
        _generation++;
        CancelHold();
        _sent.Clear();
        _offBoard = null;
        Banner = null;
        Announcement = string.Empty;
    }

    /// <summary>The hosted run's events: a feature's ending.</summary>
    public void OnDelivery(DeliveryEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e is FeatureEnded ended)
            _ = EndAsync(ended.SpecId, ended.Ending);
    }

    /// <summary>Reads the feature's facts off the UI thread, then routes the ending on it (a project changed meanwhile drops it).</summary>
    public async Task EndAsync(string specId, FeatureEnding ending)
    {
        if (Root is not { } root)
            return;
        var generation = _generation;
        var facts = await Task.Run(() => _deps.Read(root, specId)).ConfigureAwait(false);
        var done = new TaskCompletionSource();
        _deps.Dispatcher.Post(() =>
        {
            if (generation == _generation)
                Route(specId, ending, facts);
            done.TrySetResult();
        });
        await done.Task.ConfigureAwait(false);
    }

    private void Route(string specId, FeatureEnding ending, FinishFacts? facts)
    {
        var feature = facts?.Title ?? TitleOf(specId) ?? specId;
        var banner = EndingDisplay.Banner(specId, ending, feature, facts);
        var activity = _deps.Window.Now();
        var route = EndingDisplay.Route(ending, Page(), activity, _deps.Time.GetUtcNow(), Busy());
        if (route.Notify)
        {
            var notice = EndingDisplay.Notice(banner, feature, facts);
            _sent.Add(notice.Argument);
            _deps.Notices.Show(notice);
            NoticesSent++;
        }
        CancelHold();
        _offBoard = null;
        if (!route.OpenReport)
        {
            if (route.Banner)
                Show(banner);
            else
                _offBoard = banner; // review F-01: a gap or a hold on the Board: its panel says it; the banner waits for another page
            return;
        }
        // DeliveredTransition: the panel says "Feature delivered", Narrator hears it once, and after the hold the report opens,
        // if the person is still idle on the Board; otherwise the banner says it and nothing steals focus.
        Banner = null;
        Delivered?.Invoke(specId);
        Announcement = FinishText.IsDelivered(feature);
        var generation = _generation;
        _hold = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(() =>
        {
            if (generation != _generation)
                return;
            var now = _deps.Window.Now();
            if (Page() == ShellPage.Board && now.InFront && EndingDisplay.IsIdle(now, _deps.Time.GetUtcNow(), Busy()))
                Open?.Invoke(ShellPage.Report, specId);
            else
                Show(banner);
            CancelHold(); // then the Board's delivered lane is released (the report or the banner has taken over)
        }), null, MotionCatalog.ReportOpenHold, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The shell's page changed: a gap's or a hold's banner kept back on the Board shows on the next page.</summary>
    public void OnPage(ShellPage page)
    {
        if (page == ShellPage.Board || _offBoard is not { } waiting)
            return;
        _offBoard = null;
        Show(waiting);
    }

    private void Show(EndingBanner banner)
    {
        if (!_dismissed.Contains(banner.Key))
            Banner = banner; // only the latest ending shows; a newer one replaces it
    }

    /// <summary>The banner's action (never a primary): opens its page on the feature, which dismisses the banner.</summary>
    [RelayCommand]
    private void Act()
    {
        if (Banner is not { } banner)
            return;
        Dismiss();
        Open?.Invoke(banner.Target, banner.SpecId);
    }

    /// <summary>× or Esc inside the banner: hides it for this feature and ending, for good.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (Banner is not { } banner)
            return;
        _dismissed.Add(banner.Key);
        Banner = null;
    }

    /// <summary>A click on a notification or its button: the page it names, on its feature. False for an argument it does not know.</summary>
    public bool Activate(string? argument)
    {
        if (argument is null || !_sent.Contains(argument) || EndingDisplay.Parse(argument) is not { } target)
            return false; // another project's (or an unknown) notification: the window only comes forward
        if (Banner?.SpecId == target.SpecId)
            Dismiss();
        Open?.Invoke(target.Page, target.SpecId);
        return true;
    }

    private void CancelHold()
    {
        if (_hold is null)
            return;
        _hold.Dispose();
        _hold = null;
        Released?.Invoke();
    }

    public void Dispose()
    {
        _generation++;
        CancelHold();
    }
}
