using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the Conversation page shows (gap2/StatesA: empty, loading, error; Main: the conversation and the plan).</summary>
public enum ConversationState
{
    Empty,
    Loading,
    Content,

    /// <summary>A planning file cannot be read; what could be read is not guessed at.</summary>
    Unreadable,
}

/// <summary>The one action of the conversation's state panel (PlannerStates B and C, StatesA).</summary>
public enum PanelAction
{
    TryAgain,
    Continue,
    FixIt,
    FixThese,
    PlanAgain,
    OpenFolder,
    None,
}

/// <summary>A state panel in the conversation: a title, one sentence, one action, the code behind Show details.</summary>
public sealed record StatePanel(string Title, string Body, PanelAction Action, string ActionText, bool IsError, string Code, string Detail, bool OffersService)
{
    public string CodeLine => ConversationText.CodeLine(Code, Detail);
}

/// <summary>Where the Conversation's actions lead outside it (the shell's pages).</summary>
public sealed record ConversationActions(Action OpenBoard, Action OpenSettings, Action NewFeature);

/// <summary>
/// M3-14: the Conversation page (frame 1, Main): the planner (M2-16) in-process behind <see cref="IPlanner"/>, its questions
/// (answered ones stay visible, a note per answer), the reply box and the planning spend; the proposed feature (Done when,
/// tasks in delivery order, spending limit, extra know-how, how it runs) with Approve plan, Ask for changes and Open task
/// files; the M2-05 checks as plain sentences. Everything shown is read back from disk (<see cref="PlanReader"/>) on every
/// reload; only the call in flight and how the last one ended live here. No inline editing (owner Q4): the plan changes
/// through the chat or its task files, and the checks run again on approval.
/// </summary>
public sealed partial class ConversationViewModel : ObservableObject, IDisposable
{
    private readonly IPlanner _planner;
    private readonly IModelConnections _connections;
    private readonly ILauncher _launcher;
    private readonly IUiDispatcher _dispatcher;
    private readonly ConversationActions _actions;
    private PlanSnapshot? _snapshot;
    private PlanCallResult? _last;
    private PresentationError? _notApproved;
    private PresentationError? _modeProblem;
    private string? _pendingRequest;
    private string? _busySpec;
    private string? _approving;
    private bool _wasBusy;
    private string? _starting;

    /// <summary>The feature whose call just ended and whose disk is being read again (M3-22c): its mid-call snapshot is no stop.</summary>
    private string? _rereading;

    /// <summary>Disk reads started so far, and the count when the last call ended (M3-22c review: a mid-call read can land late).</summary>
    private long _reads;

    private long _rereadAfter;
    private CancellationTokenSource? _cts;
    private int _generation;
    private bool _opening;

    public ConversationViewModel(IPlanner planner, IModelConnections connections, ILauncher launcher, IUiDispatcher dispatcher,
        ConversationActions actions, AutonomyConsentViewModel consent)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        Consent = consent ?? throw new ArgumentNullException(nameof(consent));
        Consent.Closed += accepted =>
        {
            if (accepted)
                _ = RefreshAsync();
        };
        Consent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen))
                OnPropertyChanged(nameof(Scene));
        };
    }

    /// <summary>Settings' "For each feature" limit of a project (M3-15; null: none), shown with the covering consent's.</summary>
    public Func<string, decimal?> SettingsCapFor { get; init; } = _ => null;

    /// <summary>
    /// M3-28: a plan was approved (on the UI thread, before the Board opens): the shell starts it when nothing else is building,
    /// else it waits for its turn ("You approve the plan, then it runs.").
    /// </summary>
    public Action<string>? Approved { get; set; }

    private (string? SpecId, RunningKind? Kind) _boardActive;

    /// <summary>The Autonomous consent dialog of the plan's "How it runs" switch (M3-24's, for this feature).</summary>
    public AutonomyConsentViewModel Consent { get; }

    public string? Root { get; private set; }

    public string? SpecId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scene))]
    public partial ConversationState State { get; private set; }

    [ObservableProperty]
    public partial bool ShowSkeleton { get; private set; }

    [ObservableProperty]
    public partial string Eyebrow { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>The user's request, the first bubble; empty when none is known (a plan approved elsewhere).</summary>
    [ObservableProperty]
    public partial string Request { get; private set; } = string.Empty;

    /// <summary>The AI's line before its questions ("Two questions before I write the plan.").</summary>
    [ObservableProperty]
    public partial string Intro { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuestions))]
    public partial IReadOnlyList<QuestionViewModel> Questions { get; private set; } = [];

    public bool HasQuestions => Questions.Count > 0;

    /// <summary>Questions wait for their answers: the options can be chosen and "Send answers" is the primary.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scene))]
    public partial bool AwaitsAnswers { get; private set; }

    [ObservableProperty]
    public partial string AnswersHint { get; private set; } = string.Empty;

    /// <summary>The changes the user asked for, as their bubbles after the questions.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Changes { get; private set; } = [];

    /// <summary>The AI's closing line ("The plan is on the right: 5 tasks."); empty until a plan passes its checks.</summary>
    [ObservableProperty]
    public partial string PlanLine { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scene))]
    public partial bool IsThinking { get; private set; }

    [ObservableProperty]
    public partial string ThinkingSpend { get; private set; } = string.Empty;

    /// <summary>The state panel in the conversation (a failed or stopped call, a missing or incomplete plan); null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scene))]
    [NotifyPropertyChangedFor(nameof(HasPanel))]
    public partial StatePanel? Panel { get; private set; }

    /// <summary>
    /// M3-22c: whether the state panel shows. The view binds this, not <see cref="Panel"/>'s null-ness: on the owner's run a
    /// panel that went null stayed drawn (title and body kept, its button gone) beside the ready plan.
    /// </summary>
    public bool HasPanel => Panel is not null;

    /// <summary>The plan's problems (PlannerStates D): shown in the conversation with "Ask the AI to fix these".</summary>
    [ObservableProperty]
    public partial string ProblemsTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPane), nameof(Scene))]
    public partial PlanPane? Pane { get; private set; }

    public bool HasPane => Pane is not null;

    [ObservableProperty]
    public partial bool IsAutonomous { get; private set; }

    [ObservableProperty]
    public partial bool IsApproved { get; private set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    /// <summary>The state panel's and the problems' codes are open (PlannerStates: "Show details" under each panel).</summary>
    [ObservableProperty]
    public partial bool ShowCodes { get; set; }

    /// <summary>What could not be read when <see cref="State"/> is <see cref="ConversationState.Unreadable"/>.</summary>
    [ObservableProperty]
    public partial PresentationError? ReadProblem { get; private set; }

    [ObservableProperty]
    public partial bool CanApprove { get; private set; }

    /// <summary>The shown plan is being approved: its checks run again and it is committed (no AI runs, nothing to stop).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scene))]
    public partial bool IsApproving { get; private set; }

    /// <summary>
    /// The state panel's action is the page's one primary: not while a plan that can be approved is shown (Approve plan is
    /// the primary then, and the panel's action is a plain button).
    /// </summary>
    [ObservableProperty]
    public partial bool PanelIsPrimary { get; private set; } = true;

    /// <summary>
    /// Why the state panel's action and "Ask the AI to fix these" are off: another plan is worked on, or this one is being
    /// checked; empty when they can act.
    /// </summary>
    [ObservableProperty]
    public partial string ActReason { get; private set; } = string.Empty;

    /// <summary>Why Approve is off, beside it ("Fix the two problems first", "Checking the plan…"); empty when it is on or nothing is planned.</summary>
    [ObservableProperty]
    public partial string ApproveReason { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplyPlaceholder { get; private set; } = ConversationText.ReplyPlaceholder;

    [ObservableProperty]
    public partial bool CanReply { get; private set; }

    [ObservableProperty]
    public partial string PlanningCost { get; private set; } = string.Empty;

    /// <summary>No AI service is set up: planning waits, nothing is locked (M3-05's first-run rule).</summary>
    [ObservableProperty]
    public partial bool NeedsService { get; private set; }

    /// <summary>The harness's word for what is on screen (<c>questions</c>, <c>plan</c>, <c>thinking</c>...); not shown.</summary>
    public string Scene => Consent.IsOpen ? "autonomous-consent" : State switch
    {
        ConversationState.Empty => "empty",
        ConversationState.Loading => ShowSkeleton ? "loading" : "opening",
        ConversationState.Unreadable => "unreadable",
        _ when IsThinking => "thinking",
        _ when IsApproving => "approving",
        _ when Panel is not null => Panel.Action == PanelAction.PlanAgain ? "missing" : "failed",
        _ when AwaitsAnswers => "questions",
        _ when Pane is { HasErrors: true } => "problems",
        _ when IsApproved => "approved",
        _ when Pane is not null => "plan",
        _ => "content",
    };

    /// <summary>The plan's task rows changed (another feature, or a rewritten plan): the view fills them with the 40 ms stagger.</summary>
    public event Action? RowsChanged;

    /// <summary>"Ask for changes": the view puts the focus in the reply box.</summary>
    public event Action? ReplyRequested;

    /// <summary>An answered question was just confirmed (the view resolves its chosen option with Confirm).</summary>
    public event Action<IReadOnlyList<string>>? AnswersConfirmed;

    /// <summary>Shows <paramref name="specId"/>'s planning; a call in flight for another feature goes on and lands on disk.</summary>
    public Task OpenAsync(string root, string specId, bool skeleton = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        if (Root == root && SpecId == specId)
            return RefreshAsync();
        _generation++;
        (Root, SpecId, _snapshot, _last, _notApproved, _modeProblem, _pendingRequest) = (root, specId, null, null, null, null, null);
        Questions = [];
        ShowDetails = false;
        ShowCodes = false;
        ReplyText = string.Empty;
        ShowSkeleton = skeleton;
        Consent.Cancel();
        Update();
        return RefreshAsync();
    }

    /// <summary>The project changed: follow a feature being planned when none is shown; clear everything when it closed.</summary>
    public void Follow(string? root, ProjectSnapshot? project, bool opening = false, bool skeleton = false)
    {
        if (root is null)
        {
            Close();
            return;
        }
        if (Root != root)
            Close(root);
        var active = (project?.Active?.SpecId, project?.Active?.Running?.Kind);
        if (_boardActive != active)
        {
            _boardActive = active;
            Update();
        }
        if (_opening != opening || (opening && ShowSkeleton != skeleton))
        {
            (_opening, ShowSkeleton) = (opening, opening && skeleton);
            Update();
        }
        if (SpecId is null && project?.Queue.FirstOrDefault(q => q.Status is QueueStatus.Planning or QueueStatus.AwaitingApproval) is { } planning)
            _ = OpenAsync(root, planning.SpecId);
        else if (SpecId is not null)
            _ = RefreshAsync();
    }

    private void Close(string? root = null)
    {
        _generation++;
        _cts?.Cancel();
        (Root, SpecId, _snapshot, _last, _notApproved, _modeProblem, _pendingRequest) = (root, null, null, null, null, null, null);
        Questions = [];
        Consent.Cancel();
        Update();
    }

    /// <summary>Reads the shown feature's planning from disk (off the UI thread) and shows it, unless another feature is shown by then.</summary>
    public async Task RefreshAsync()
    {
        if (Root is not { } root || SpecId is not { } spec)
            return;
        var generation = _generation;
        var started = Interlocked.Increment(ref _reads);
        var read = await Task.Run(() => PlanReader.Read(root, spec, SettingsCapFor(root))).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (generation != _generation)
                return;
            _snapshot = read;
            if (_rereading == spec && started > _rereadAfter)
                _rereading = null; // only a read started after the call ended; an older one still holds the mid-call state
            if (read.Phase is not null)
                _pendingRequest = null; // the planner saved the request
            Update();
        }).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="action"/> through the dispatcher and completes once it ran.</summary>
    private Task OnUi(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.SetResult();
            }
        });
        return done.Task;
    }

    /// <summary>Stops a call in flight (the window closes); the planner stops at its next safe point.</summary>
    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>A request's first line, short enough for a heading (a new feature has no title until the plan is written).</summary>
    public static string FirstLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var line = text.Trim().Split('\n', 2)[0].Trim();
        return line.Length <= 80 ? line : line[..79].TrimEnd() + "…";
    }
}
