using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Review;

/// <summary>What the Review page shows (gap2/StatesA): nothing to review, loading, the task, or a task that could not be read.</summary>
public enum ReviewState
{
    Empty,
    Loading,
    Content,
    Failed,
}

/// <summary>The "What changed" part, apart from the page (StatesA: a diff Git cannot read leaves the proof on screen).</summary>
public enum DiffState
{
    Loading,
    Ready,
    Failed,
}

/// <summary>One file button above the diff: "src/export/stream.ts +17 −4"; M3-34: "Allowed by you" on a file the person allowed.</summary>
public sealed record FileChip(int Index, string Path, string Added, string Deleted, string AutomationName, bool Selected)
{
    /// <summary>M3-34: <see cref="ReviewText.AllowedByYou"/> when the person allowed this file for the task, else empty.</summary>
    public string Allowed { get; init; } = string.Empty;
}

/// <summary>
/// M3-12: the Review page (main/Review; frame 3's details behind Show details; gap2/StatesA). It follows the open project: with
/// nothing chosen it shows the task waiting for the person's acceptance, else the last delivered one; a Board card opens its
/// own task. Reads happen off the UI thread, facts and diff apart; a reload that changes nothing drawn redraws nothing. When
/// the task on screen becomes Delivered while the page is shown, <see cref="ProofMoment"/> fires once (premium bar 2).
/// </summary>
public sealed partial class ReviewViewModel(ReviewDeps deps) : ObservableObject, IDisposable
{
    private readonly ReviewDeps _deps = deps ?? throw new ArgumentNullException(nameof(deps));
    private ReviewFacts? _facts;
    private string? _diffKey;
    private string? _cardKey;
    private bool _pinned;
    private ProjectSnapshot? _snapshot;
    private int _generation;

    /// <summary>Bumped when the page shows another task or is cleared (never by a reload): an answer or an Open in editor that
    /// finishes after that belongs to what was on screen before and is dropped.</summary>
    private int _showing;
    private ITimer? _skeletonTimer;

    public string? Root { get; private set; }

    public ReviewTarget? Target { get; private set; }

    /// <summary>The shell says whether the page is on screen (the Proof moment plays only for a task being watched).</summary>
    public bool IsShown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord))]
    public partial ReviewState State { get; private set; } = ReviewState.Empty;

    /// <summary>Loading for longer than 300 ms: the skeleton shows (S10's rule, as the Board's).</summary>
    [ObservableProperty]
    public partial bool ShowSkeleton { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPage), nameof(SceneWord))]
    public partial ReviewPage? Page { get; private set; }

    public bool HasPage => Page is not null;

    /// <summary>The page's coded error (<see cref="ReviewState.Failed"/>); its code shows behind Show details.</summary>
    [ObservableProperty]
    public partial PresentationError? Problem { get; private set; }

    /// <summary>The owner's choice ("Simple first" answer 2): the summary first, the diff one click away.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord), nameof(ChangesLabel))]
    public partial bool ChangesOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord), nameof(ViewLabel))]
    public partial bool SideBySide { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VerdictDetailsLabel))]
    public partial bool VerdictDetailsOpen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProofDetailsLabel))]
    public partial bool ProofDetailsOpen { get; private set; }

    [ObservableProperty]
    public partial bool CodesOpen { get; private set; }

    public string ChangesLabel => ChangesOpen ? ReviewText.HideChanges : ReviewText.ShowChanges;

    /// <summary>The toggle names the other view: "Side by side" while one column shows (main/Review), "One column" otherwise.</summary>
    public string ViewLabel => SideBySide ? ReviewText.OneColumn : ReviewText.SideBySide;

    public string VerdictDetailsLabel => VerdictDetailsOpen ? ReviewText.HideDetails : ReviewText.VerdictDetails;

    public string ProofDetailsLabel => ProofDetailsOpen ? ReviewText.HideDetails : ReviewText.ProofDetails;

    /// <summary>The task on screen became Delivered while the page was shown (the Proof moment; once per transition).</summary>
    public event Action? ProofMoment;

    /// <summary>
    /// A stable word for the harness (not shown): <c>review:empty</c>, <c>review:loading</c>, <c>review:content</c>,
    /// <c>review:changes</c>, <c>review:side-by-side</c>, <c>review:supervised</c>, <c>review:note</c>, <c>review:answered</c>,
    /// <c>review:changes-failed</c>, <c>review:failed</c>; <c>review:counting</c> while the closed changes are still being read.
    /// </summary>
    public string SceneWord => State switch
    {
        ReviewState.Empty => "review:empty",
        ReviewState.Loading => "review:loading",
        ReviewState.Failed => "review:failed",
        _ when Answered => "review:answered",
        _ when NoteOpen => "review:note",
        _ when ChangesOpen && DiffState == DiffState.Failed => "review:changes-failed",
        _ when ChangesOpen && DiffState == DiffState.Ready => SideBySide ? "review:side-by-side" : "review:changes",
        _ when ChangesOpen => "review:changes-loading",
        _ when DiffState == DiffState.Loading => "review:counting", // the counts under What changed are still being read
        _ when Page is { Supervised: true } => "review:supervised",
        _ => "review:content",
    };

    /// <summary>The shell's feed: a new project resets the page; with nothing chosen it follows the default task, and it rereads the task on screen when its card changed.</summary>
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
        _snapshot = snapshot;
        // The default task changes only while nobody is reading the page: an open diff or details never switch task under the reader.
        if (!_pinned && (Target is null || !IsShown) && ReviewReader.Pick(snapshot) is { } pick && pick != Target)
        {
            Show(pick);
            return;
        }
        if (Target is null)
        {
            State = ReviewState.Empty;
            return;
        }
        var key = CardKey(snapshot, Target);
        if (key is not null && !string.Equals(key, _cardKey, StringComparison.Ordinal))
        {
            _cardKey = key;
            _ = LoadAsync(quiet: true);
        }
    }

    /// <summary>A Board card was opened: its task, kept until another project opens.</summary>
    public Task OpenAsync(string root, ReviewTarget target)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(target);
        if (!string.Equals(root, Root, StringComparison.Ordinal))
            Clear();
        Root = root;
        _pinned = true;
        return Show(target);
    }

    private Task Show(ReviewTarget target)
    {
        Target = target;
        _facts = null;
        _diffKey = null;
        _cardKey = _snapshot is null ? null : CardKey(_snapshot, target);
        ChangesOpen = false;
        VerdictDetailsOpen = false;
        ProofDetailsOpen = false;
        SelectedFile = 0;
        ResetAnswer();
        return LoadAsync(quiet: false);
    }

    /// <summary>Try again (the page's error).</summary>
    public Task ReloadAsync() => Target is null ? Task.CompletedTask : LoadAsync(quiet: false);

    private async Task LoadAsync(bool quiet)
    {
        if (Root is not { } root || Target is not { } target)
            return;
        var generation = ++_generation;
        if (!quiet || _facts is null)
            BeginLoading();
        var read = await Task.Run(() =>
        {
            _ = _deps.Labs(string.Empty); // loads the catalog here, off the UI thread, before the page is drawn
            return ReviewReader.Read(root, target);
        }).ConfigureAwait(false);
        ReviewFacts? diffFor = null; // set on the UI thread: _facts is never read off it
        await OnUi(() =>
        {
            if (generation != _generation)
                return;
            StopSkeleton();
            if (Apply(read) is not null)
                diffFor = _facts;
        }).ConfigureAwait(false);
        if (diffFor is not null)
            await LoadDiffAsync(root, diffFor, generation).ConfigureAwait(false);
    }

    /// <summary>Applies a read; returns the diff key when the diff must be read again.</summary>
    private string? Apply(Result<ReviewFacts, PresentationError> read)
    {
        if (!read.TryGetValue(out var facts))
        {
            (_facts, Page, Problem, State) = (null, null, read.Error, ReviewState.Failed);
            return null;
        }
        Problem = null;
        var before = _facts;
        if (facts.Stage == ReviewStage.NotReviewed)
        {
            (_facts, Page, State) = (facts, null, ReviewState.Empty);
            return null;
        }
        _facts = facts;
        AcceptCommand.NotifyCanExecuteChanged();
        OpenNoteCommand.NotifyCanExecuteChanged();
        SendBackCommand.NotifyCanExecuteChanged();
        if (before is null || before.Signature != facts.Signature || Page is null)
            Page = ReviewDisplay.Page(facts, _deps.Labs, _deps.Time.GetLocalNow());
        State = ReviewState.Content;
        if (before is { IsDelivered: false } && facts.IsDelivered && IsShown)
            ProofMoment?.Invoke();
        var key = facts.DiffBase + ".." + facts.DiffHead;
        if (key == _diffKey)
            return null;
        _diffKey = key;
        DiffState = DiffState.Loading;
        return key;
    }

    private void BeginLoading()
    {
        State = ReviewState.Loading;
        StopSkeleton();
        var generation = _generation;
        _skeletonTimer = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(() =>
        {
            if (generation == _generation && State == ReviewState.Loading)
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
        (Root, Target, _facts, _diffKey, _cardKey, _pinned, _diff, _snapshot) = (null, null, null, null, null, false, DiffSet.Empty, null);
        (Page, Problem, State, DiffState, DiffProblem) = (null, null, ReviewState.Empty, DiffState.Loading, null);
        (Counts, Files, UnifiedRows, SideRows, FileNote, MoreFiles) = (string.Empty, [], [], [], string.Empty, string.Empty);
        ChangesOpen = false;
        SelectedFile = 0;
        ResetAnswer();
    }

    /// <summary>What on the card says the task moved (status, column, commit, tries, wait); null when the task is not on the lane.</summary>
    private static string? CardKey(ProjectSnapshot snapshot, ReviewTarget target) =>
        snapshot.Active is { } lane && lane.SpecId == target.SpecId && lane.Cards.FirstOrDefault(c => c.TaskId == target.TaskId) is { } c
            ? string.Join('|', c.Status, c.Column, c.Commit, c.Attempt, c.Rejections, c.WaitingFor, c.Usd)
            : null;

    /// <summary>Runs <paramref name="action"/> through the dispatcher and completes once it ran.</summary>
    private Task OnUi(Action action)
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
    }
}
