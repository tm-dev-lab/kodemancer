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
    public partial StatePanel? Panel { get; private set; }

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
        var read = await Task.Run(() => PlanReader.Read(root, spec, SettingsCapFor(root))).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (generation != _generation)
                return;
            _snapshot = read;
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

    /// <summary>Every shown word from the snapshot, the call in flight and how the last call ended.</summary>
    private void Update()
    {
        var s = _snapshot;
        NeedsService = Root is not null && _connections.Count() == 0;
        State = Root is not null && _opening && SpecId is null ? ConversationState.Loading
            : Root is null || SpecId is null ? ConversationState.Empty
            : s is null ? ConversationState.Loading
            : s.Problem is { } p && p.Code != PlannerCodes.PlanMissing ? ConversationState.Unreadable
            : ConversationState.Content;
        ReadProblem = State == ConversationState.Unreadable ? s?.Problem : null;
        IsThinking = _busySpec is not null && _busySpec == SpecId;
        IsApproving = _approving is not null && _approving == SpecId;
        var request = s?.Request ?? _pendingRequest;
        Title = FirstLine(s?.Plan?.Spec.Title ?? request ?? string.Empty);
        IsApproved = s?.Approved == true;
        Eyebrow = IsApproved ? ConversationText.ApprovedEyebrow : ConversationText.PlanningEyebrow;
        Request = request ?? string.Empty;
        SyncQuestions(s);
        AwaitsAnswers = s?.AwaitsAnswers == true;
        Intro = Questions.Count == 0 ? string.Empty : ConversationText.QuestionsFirst(Questions.Count);
        Changes = s?.Changes ?? [];
        var pane = s is null ? null : ConversationDisplay.Pane(s);
        if (pane is not null && s?.Approved == true && _boardActive.SpecId is { } active && active == SpecId)
            pane = pane with { Eyebrow = ConversationText.ActivePaneEyebrow(_boardActive.Kind) }; // M3-28 (review note 6): honest about the lane
        if (pane?.RowsDigest != Pane?.RowsDigest && pane is not null)
            _dispatcher.Post(() => RowsChanged?.Invoke()); // after the rows are bound
        Pane = pane;
        IsAutonomous = s?.Consent is not null;
        PlanLine = pane is { HasErrors: false } ? ConversationText.PlanOnTheRight(pane.Tasks.Count) : string.Empty;
        ProblemsTitle = pane is { HasErrors: true } ? ConversationText.ThingsToFix(pane.Errors.Count) : string.Empty;
        ThinkingSpend = ConversationText.SpentSoFar(ShellText.Usd(s?.PlanningUsd ?? 0m));
        PlanningCost = s is null ? string.Empty : ConversationText.PlanningCost(ShellText.Usd(s.PlanningUsd));
        Panel = IsThinking || s is null ? null : PanelFor(s, pane);
        CanApprove = pane is { HasErrors: false } && !IsApproved && !AwaitsAnswers && !IsBusy;
        PanelIsPrimary = pane is not { HasErrors: false } || IsApproved;
        ApproveReason = IsApproving ? ConversationText.CheckingPlan
            : pane is { HasErrors: true } ? ConversationText.FixFirst(pane.Errors.Count)
            : IsBusy && !IsThinking && !IsApproved ? ConversationText.WaitsForOtherPlan
            : string.Empty;
        ActReason = IsApproving ? ConversationText.CheckingPlan : IsBusy && !IsThinking ? ConversationText.WaitsForOtherPlan : string.Empty;
        var started = s?.Phase is not null;
        ReplyPlaceholder = IsThinking ? ConversationText.ReplyWhileThinking
            : IsApproving ? ConversationText.ReplyWhileChecking
            : AwaitsAnswers ? ConversationText.ReplyWhileQuestions
            : IsApproved ? ConversationText.ReplyApproved
            : NeedsService ? ConversationText.ReplyNeedsService
            : ConversationText.ReplyPlaceholder;
        CanReply = started && !IsApproved && !AwaitsAnswers && !NeedsService && !IsBusy;
        AnswersHint = AwaitsAnswers && Questions.Any(q => q.Chosen is null) ? ConversationText.ChooseEach : string.Empty;
        NotifyCommands();
        OnPropertyChanged(nameof(Scene));
        if (_wasBusy != IsBusy)
        {
            _wasBusy = IsBusy;
            OnPropertyChanged(nameof(IsBusy)); // the shell turns Start planning and "Plan this" off and on with it
        }
    }

    private StatePanel? PanelFor(PlanSnapshot s, PlanPane? pane)
    {
        if (s.Problem is { Code: PlannerCodes.PlanMissing } missing)
            return new(ConversationText.MissingTitle, ConversationText.MissingBody, PanelAction.PlanAgain, ConversationText.PlanItAgain, true, missing.Code, missing.Detail, false);
        if (_modeProblem is { } mode)
            return new(AutonomyText.NotWithdrawn, string.Empty, PanelAction.None, string.Empty, true, mode.Code, mode.Detail, false);
        if (_notApproved is { } refused)
            return new(ConversationText.NotApprovedTitle, ConversationText.NotApproved(refused.Code), PanelAction.None, string.Empty, true, refused.Code, refused.Detail, false);
        if (_last is { End: PlannerEnd.PlanHasErrors } && pane is null)
            return new(ConversationText.IncompleteTitle, ConversationText.IncompleteBody, PanelAction.FixIt, ConversationText.AskToFixIt, false, _last.Code, _last.Detail ?? string.Empty, false);
        if (_last is { End: PlannerEnd.Failed or PlannerEnd.Cancelled or PlannerEnd.BudgetExceeded } last)
        {
            var (title, body) = ConversationText.Failure(last.End, last.Code);
            var stopped = last.End == PlannerEnd.Cancelled;
            return new(title, body, stopped ? PanelAction.Continue : PanelAction.TryAgain, stopped ? ConversationText.ContinuePlanning : ConversationText.TryAgain,
                !stopped, last.Code, last.Detail ?? string.Empty, last.Code is PlannerCodes.PlannerUnavailable or PlannerCodes.PlannerStopped);
        }
        // Reopened after a stop (the app closed mid-planning): the request is kept; nothing runs until the user continues.
        if (s.Phase == PlannerPhase.Planning && pane is null && !s.AwaitsAnswers && _starting != s.SpecId)
            return new(ConversationText.StoppedTitle, ConversationText.StoppedBody, PanelAction.Continue, ConversationText.ContinuePlanning, false,
                PlannerCodes.PlannerStopped, string.Empty, false);
        return null;
    }

    /// <summary>Keeps the question view models (and the choices being made) while the same questions are read again.</summary>
    private void SyncQuestions(PlanSnapshot? s)
    {
        var questions = s?.Questions ?? [];
        PlanAnswer? AnswerOf(PlanQuestion q) => s!.Answers.FirstOrDefault(a => a.QuestionId == q.Id);
        if (questions.Count == Questions.Count && questions.Select((q, i) => Questions[i].Matches(q, AnswerOf(q))).All(m => m))
            return;
        var wasWaiting = Questions.Any(q => !q.Answered);
        Questions = questions.Select((q, i) => new QuestionViewModel(SpecId!, q, i + 1, questions.Count, AnswerOf(q), Update)).ToList();
        if (wasWaiting && Questions.Count > 0 && Questions.All(q => q.Answered))
            _dispatcher.Post(() => AnswersConfirmed?.Invoke(Questions.Select(q => q.Id).ToList()));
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
