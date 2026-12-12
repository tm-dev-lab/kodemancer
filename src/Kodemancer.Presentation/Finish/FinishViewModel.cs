using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Finish;

/// <summary>What the three pages show (gap2/StatesB): no feature, loading, the feature, or a feature that could not be read.</summary>
public enum FinishState
{
    Empty,
    Loading,
    Content,
    Failed,
}

/// <summary>The three pages of a feature's end.</summary>
public enum FinishPageKind
{
    FinalCheck,
    Delivery,
    Report,
}

/// <summary>Check again's hand-off (Hosting's <c>DeliveryService.CheckHandoff</c>; tests: a fake). Runs off the UI thread.</summary>
public delegate Result<HandoffState, PresentationError> CheckHandoff(string root, string specId);

/// <summary>What the pages use from outside, so tests swap each for a fake.</summary>
/// <param name="CapUsd">The project's run cap now (the snapshot's and the hosted run's source, M3-28).</param>
public sealed record FinishDeps(IUiDispatcher Dispatcher, TimeProvider Time, IClipboard Clipboard, ILauncher Launcher,
    Func<string, decimal?> CapUsd, CheckHandoff CheckHandoff)
{
    /// <summary>The app's Check again: the hand-off once more, under the feature's run lock (DLV-001: never forced).</summary>
    public static Result<HandoffState, PresentationError> HostedCheck(string root, string specId)
    {
        var done = Hosting.Delivery.DeliveryService.CheckHandoff(Hosting.HostContext.System(), root, specId, askForIdentity: true);
        return done.IsSuccess ? done.Value : new PresentationError(done.Error.Code, done.Error.Message);
    }

    /// <summary>M3-22i: opens a project file from "Try it" ("Open README.md") the M3-12 way; tests: a fake, nothing opens.</summary>
    public Review.IFileOpener Opener { get; init; } = Review.NoFileOpener.Instance;

    /// <summary>M3-38: the name and email form's write for a project (Hosting, through the process runner; tests: a fake).</summary>
    public Func<string, IdentitySave> SaveIdentity { get; init; } =
        root => IdentityFormViewModel.Hosted(new Hosting.Processes.SystemProcessRunner(), () => root);

    /// <summary>M3-39: the same-file answer (Hosting, under the run lock; no model is called).</summary>
    public AnswerSameFile AnswerSameFile { get; init; } = (root, specId, choices, shown) =>
    {
        var done = Hosting.Delivery.SameFileService.Answer(Hosting.HostContext.System(), root, specId, choices, shown);
        return done.IsSuccess ? done.Value : new PresentationError(done.Error.Code, done.Error.Message);
    };

    /// <summary>M3-39: Restore (Hosting, under the run lock).</summary>
    public RestoreBackup RestoreBackup { get; init; } = (root, specId, backupId) =>
    {
        var done = Hosting.Delivery.SameFileService.Restore(Hosting.HostContext.System(), root, specId, backupId);
        return done.IsSuccess ? done.Value : new PresentationError(done.Error.Code, done.Error.Message);
    };
}

/// <summary>
/// M3-13: the Final check, Delivery and Final report pages of one feature (main/FinalCheck, main/Handoff, gap2/FinalReport,
/// gap2/StatesB; frames 7 and 8 behind Show details). It follows the open project: the feature holding the delivery slot, else
/// the one completed last; "Open the delivery" pins a feature. Facts are read off the UI thread; a reload whose signature is
/// the same redraws nothing. While the tests run again, the hosted run's events move the steps (no read). When the feature
/// reaches the user's branch while Delivery is shown, <see cref="ProofMoment"/> fires once (premium bar 2).
/// </summary>
public sealed partial class FinishViewModel(FinishDeps deps) : ObservableObject, IDisposable
{
    private readonly FinishDeps _deps = deps ?? throw new ArgumentNullException(nameof(deps));
    private FinishFacts? _facts;
    private RerunProgress _rerun = RerunProgress.None;
    private string? _pinned;
    private string? _key;
    private int _generation;
    private ITimer? _skeletonTimer;

    public string? Root { get; private set; }

    public string? SpecId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FinalCheckWord), nameof(DeliveryWord), nameof(ReportWord))]
    public partial FinishState State { get; private set; } = FinishState.Empty;

    [ObservableProperty]
    public partial bool ShowSkeleton { get; private set; }

    [ObservableProperty]
    public partial PresentationError? Problem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FinalCheckWord), nameof(HasFinalCheck))]
    public partial FinalCheckPage? FinalCheck { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeliveryWord), nameof(HasDelivery))]
    public partial DeliveryPage? Delivery { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReportWord), nameof(HasReport))]
    public partial ReportPage? Report { get; private set; }

    /// <summary>"Next in line: … has started." under the report; empty when nothing started after it.</summary>
    [ObservableProperty]
    public partial string NextInLine { get; private set; } = string.Empty;

    /// <summary>A real change worth saying once (the feature reached main, Check again's or Save's outcome).</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    /// <summary>
    /// Review F-02: the rerun step that just resolved, in words ("Add an Export button: passed"), shown in its own polite live
    /// region on the Final check page, so what Narrator says is the text on screen.
    /// </summary>
    [ObservableProperty]
    public partial string RerunAnnouncement { get; private set; } = string.Empty;

    public bool HasFinalCheck => FinalCheck is not null;

    public bool HasDelivery => Delivery is not null;

    public bool HasReport => Report is { Ready: true };

    /// <summary>The feature reached the user's branch while Delivery was shown (once per transition).</summary>
    public event Action? ProofMoment;

    /// <summary>The harness's words (not shown): <c>final-check:not-yet</c>, <c>:rerunning</c>, <c>:all-met</c>, <c>:fix</c>,
    /// <c>:still-not-met</c>, <c>:declined</c>, <c>:not-run</c>, <c>:none</c>, <c>:loading</c>, <c>:failed</c>, <c>:empty</c>.</summary>
    public string FinalCheckWord => "final-check:" + (Common() ?? FinalCheck?.Stage switch
    {
        FinalCheckStage.NotYet => "not-yet",
        FinalCheckStage.Rerunning => "rerunning",
        FinalCheckStage.StillNotMet => "still-not-met",
        FinalCheckStage.Declined => "declined",
        FinalCheckStage.NotRun => "not-run",
        FinalCheckStage.None => "none",
        _ when FinalCheck?.Fix is not null => "fix",
        _ => "all-met",
    });

    /// <summary><c>delivery:not-yet</c>, <c>:putting</c>, <c>:identity-waiting</c>, <c>:identity-form</c>, <c>:identity-error</c>,
    /// <c>:identity-saved</c>, <c>:saved</c> (G3's bar, over any stage), <c>:delivered</c>, <c>:held</c>,
    /// <c>:same-file</c>, <c>:same-file-differences</c>, <c>:same-file-per-file</c>, <c>:same-file-applying</c> (M3-39), <c>:left-as-is</c>, <c>:loading</c>, <c>:failed</c>, <c>:empty</c>.</summary>
    public string DeliveryWord => "delivery:" + (Common() ?? (SavedBarOpen ? "saved" : null) ?? Delivery?.Stage switch
    {
        DeliveryStage.NotYet => "not-yet",
        DeliveryStage.Putting when Delivery.WaitingForIdentity => IdentityWord,
        DeliveryStage.Putting => "putting",
        DeliveryStage.Delivered => "delivered",
        DeliveryStage.Held => "held",
        DeliveryStage.SameFile => SameFileWord, // M3-39
        _ => "left-as-is",
    });

    /// <summary><c>report:content</c>, <c>:not-yet</c>, <c>:loading</c>, <c>:failed</c>, <c>:empty</c>.</summary>
    public string ReportWord => "report:" + (Common() ?? (HasReport ? "content" : "not-yet"));

    private string? Common() => State switch
    {
        FinishState.Empty => "empty",
        FinishState.Loading => "loading",
        FinishState.Failed => "failed",
        _ => null,
    };

    /// <summary>The shell's feed: a new project resets the pages; the feature followed is the pinned one, else the active one, else the last delivered.</summary>
    public void Follow(string? root, ProjectSnapshot? snapshot)
    {
        if (root is null)
        {
            Clear();
            return;
        }
        if (!string.Equals(root, Root, StringComparison.Ordinal))
        {
            Clear();
            Root = root;
        }
        if (snapshot is null)
            return;
        var target = _pinned ?? snapshot.Active?.SpecId ?? snapshot.LastDelivered?.SpecId;
        NextInLine = snapshot.Active is { } next && next.SpecId != target && _facts?.IsCompleted == true ? FinishText.NextInLine(next.Title) : string.Empty;
        if (target is null)
        {
            SpecId = null;
            _facts = null;
            (FinalCheck, Delivery, Report, State) = (null, null, null, FinishState.Empty);
            UpdateBoardPanel(); // M3-22h
            return;
        }
        var key = Key(snapshot, target);
        if (target != SpecId)
        {
            Show(target, key);
            return;
        }
        if (!string.Equals(key, _key, StringComparison.Ordinal))
        {
            _key = key;
            _ = LoadAsync(quiet: true);
        }
    }

    /// <summary>"Open the delivery" (the Board's last delivered line): that feature, kept until another project opens.</summary>
    public Task OpenAsync(string root, string specId)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        if (!string.Equals(root, Root, StringComparison.Ordinal))
            Clear();
        Root = root;
        _pinned = specId;
        return specId == SpecId && _facts is not null ? LoadAsync(quiet: true) : Show(specId, null);
    }

    /// <summary>The navigation opened a page: it follows the project again (an earlier "Open the delivery" no longer holds).</summary>
    public void Unpin() => _pinned = null;

    /// <summary>The hosted run's events: the rerun's steps move without a read.</summary>
    public void OnDelivery(DeliveryEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.SpecId != SpecId || _facts is not { } facts)
            return;
        FollowSameFile(); // M3-39: frame 5's steps
        var next = _rerun.Apply(e);
        if (ReferenceEquals(next, _rerun))
            return;
        _rerun = next;
        var before = FinalCheck;
        FinalCheck = FinalCheckDisplay.Page(facts, _rerun);
        UpdateBoardPanel(); // M3-22h
        if (Shown == FinishPageKind.FinalCheck && before is not null && e is ProofEntryFinished && FinalCheck.Rerun.Count == before.Rerun.Count)
        {
            var resolved = FinalCheck.Rerun.Where((r, i) => r.State != before.Rerun[i].State && r.State is RowState.Passed or RowState.Failed).ToList();
            if (resolved.Count > 0)
                RerunAnnouncement = resolved[^1].AutomationName;
        }
    }

    /// <summary>Try again (the pages' error).</summary>
    public Task ReloadAsync() => SpecId is null ? Task.CompletedTask : LoadAsync(quiet: false);

    private Task Show(string specId, string? key)
    {
        SpecId = specId;
        _key = key;
        _facts = null;
        _rerun = RerunProgress.None;
        ResetActions();
        return LoadAsync(quiet: false);
    }

    private async Task LoadAsync(bool quiet)
    {
        if (Root is not { } root || SpecId is not { } specId)
            return;
        var generation = ++_generation;
        if (!quiet || _facts is null)
            BeginLoading();
        var read = await Task.Run(() => FinishReader.Read(root, specId, new RunCap(_deps.CapUsd(root), false))).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (generation != _generation)
                return;
            StopSkeleton();
            Apply(read);
        }).ConfigureAwait(false);
    }

    private void Apply(Result<FinishFacts, PresentationError> read)
    {
        if (!read.TryGetValue(out var facts))
        {
            (_facts, FinalCheck, Delivery, Report, Problem, State) = (null, null, null, null, read.Error, FinishState.Failed);
            UpdateBoardPanel(); // M3-22h
            return;
        }
        Problem = null;
        var before = _facts;
        _facts = facts;
        if (before is not null && before.Signature == facts.Signature && FinalCheck is not null)
        {
            State = FinishState.Content; // nothing drawn changed: the same pages stay
            return;
        }
        if (before?.Final?.At != facts.Final?.At)
            _rerun = RerunProgress.None; // a saved verdict replaces the live marks
        var now = _deps.Time.GetLocalNow();
        FinalCheck = FinalCheckDisplay.Page(facts, _rerun);
        UpdateBoardPanel(); // M3-22h
        Delivery = DeliveryDisplay.Page(facts, now);
        Report = ReportDisplay.Page(facts, now);
        State = FinishState.Content;
        AskForIdentityIfWaiting(); // M3-38 (G1)
        if (before is not null && before.SpecId == facts.SpecId && before.Handoff?.IsDelivered != true && facts.Handoff?.IsDelivered == true)
        {
            if (Shown == FinishPageKind.Delivery)
                ProofMoment?.Invoke();
            if (Shown is not null)
                Announcement = Delivery.Headline;
        }
    }

    private void BeginLoading()
    {
        State = FinishState.Loading;
        StopSkeleton();
        var generation = _generation;
        _skeletonTimer = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(() =>
        {
            if (generation == _generation && State == FinishState.Loading)
                ShowSkeleton = true;
        }), null, MotionCatalog.SkeletonDelay, Timeout.InfiniteTimeSpan);
    }

    private void StopSkeleton()
    {
        _skeletonTimer?.Dispose();
        _skeletonTimer = null;
        ShowSkeleton = false;
    }

    private void Clear()
    {
        _generation++;
        StopSkeleton();
        (Root, SpecId, _facts, _pinned, _key, _rerun) = (null, null, null, null, null, RerunProgress.None);
        (FinalCheck, Delivery, Report, Problem, State, NextInLine) = (null, null, null, null, FinishState.Empty, string.Empty);
        UpdateBoardPanel(); // M3-22h
        ResetActions();
    }

    /// <summary>What on the Board says the feature moved: its lane (status, delivered, cards) or its last-delivered line.</summary>
    private static string Key(ProjectSnapshot snapshot, string specId)
    {
        if (snapshot.Active is { } lane && lane.SpecId == specId)
            return string.Join('|', lane.Status, lane.Delivered, lane.Total, lane.Running?.Kind, lane.Spend.Usd,
                string.Join(',', lane.Cards.Select(c => c.TaskId + ":" + c.Status + ":" + c.Commit)));
        return snapshot.LastDelivered is { } last && last.SpecId == specId
            ? string.Join('|', "done", last.Handoff?.Code, last.Handoff?.At, last.Usd)
            : "other";
    }

    private Task OnUi(Action action) // the dispatcher, then completes once it ran (the race tests queue it)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _deps.Dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.TrySetResult();
            }
        });
        return done.Task;
    }

    public void Dispose()
    {
        _generation++;
        StopSkeleton();
        _savedBarTimer?.Dispose();
        StopPanelClock(); // M3-22h
    }
}
