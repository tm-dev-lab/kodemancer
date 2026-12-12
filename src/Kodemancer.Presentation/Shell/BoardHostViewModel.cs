using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>What the Board page shows.</summary>
public enum BoardHostState
{
    /// <summary>Reading for the first time; the skeleton shows only after 300 ms (S5, S10).</summary>
    Opening,

    /// <summary>A repository without <c>.kodemancer</c> (S4).</summary>
    NewProject,

    /// <summary>The project was read: the lane or "No feature is running", then In line and Ideas. A damaged state file shows its card (S7).</summary>
    Content,

    /// <summary>Nothing could be read (the folder is no longer a repository): the coded error, no snapshot.</summary>
    Failed,
}

/// <summary>S7's card: a feature whose state file cannot be read; the file, the parser's words and the code are its details (M3-35).</summary>
public sealed record StateErrorCard(string SpecId, string Title, string Body, string File, string Detail, string Code, string Folder)
{
    public static StateErrorCard? For(ProjectView project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.StateProblem is not { } p || p.File is null)
            return null;
        var rel = Path.GetRelativePath(project.Root, p.File).Replace('\\', '/');
        return new(p.SpecId, ShellText.FeatureCantBeShown(p.Title), ShellText.StateDamaged, rel, p.Detail, p.Code,
            Path.GetDirectoryName(p.File)!);
    }
}

/// <summary>
/// M3-05: the Board page host: its header (title, the project line, New feature) and the shell-level states S4, S5 and
/// S7. M3-06 (vertical slice, read-only): the active lane (<see cref="Lane"/>, updated in place so a card that changes
/// column can move), "No feature is running", In line and Ideas. No actions here: the approval and stuck panels are M3-10's,
/// Open on a row is M3-14's. M3-24 UI part A: the lane's Guided | Autonomous switch is live (<see cref="IsAutonomous"/>,
/// <see cref="ChooseAutonomousCommand"/>, <see cref="ChooseGuidedCommand"/>) with its consent dialog (<see cref="Consent"/>).
/// </summary>
public sealed partial class BoardHostViewModel : ObservableObject, IDisposable
{
    /// <summary>M3-38: "Nothing started. …" after the name and email form was cancelled before a run; empty otherwise.</summary>
    [ObservableProperty]
    public partial string StartLine { get; set; } = string.Empty;

    private readonly ILauncher _launcher;
    private readonly Action _newFeature;
    private string? _root;

    /// <param name="resume">M3-24: the banner's Resume, the same act as the title bar's (the shell owns the one Pause).</param>
    /// <param name="raise">M3-24: the raise-the-limit flyout (the 80% notice and a stopped feature's row).</param>
    /// <param name="time">M3-22j: the clock of who is working ("for 6 s", "so far"); the system's by default.</param>
    /// <param name="dispatcher">M3-22j: where the flyout's once-a-second tick runs; without one the flyout does not tick.</param>
    public BoardHostViewModel(ILauncher launcher, Action newFeature, AutonomyConsentViewModel? consent = null, Action? resume = null,
        RaiseLimitViewModel? raise = null, TimeProvider? time = null, Session.IUiDispatcher? dispatcher = null)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _time = time ?? TimeProvider.System;
        _dispatcher = dispatcher;
        _live = new LiveWork(_time);
        Lane.WorkingOpenChanged += SyncWorkingClock;
        _newFeature = newFeature ?? throw new ArgumentNullException(nameof(newFeature));
        _resume = resume ?? (() => { });
        Raise = raise ?? new RaiseLimitViewModel(TimeProvider.System, RaiseLimitViewModel.Continue);
        Raise.Raised += () => Notice = null; // the new limit warns again at its own 80%
        Consent = consent ?? new AutonomyConsentViewModel(new SystemProcessRunner(), TimeProvider.System);
        Consent.Closed += OnConsentClosed;
        Consent.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AutonomyConsentViewModel.IsOpen) or nameof(AutonomyConsentViewModel.Identity))
                OnPropertyChanged(nameof(ConsentScene));
        };
    }

    /// <summary>The Autonomous consent dialog (M3-24), drawn over the dimmed board with the lane's header lit.</summary>
    public AutonomyConsentViewModel Consent { get; }

    /// <summary>The switch's selection: the active feature has its own consent (read from the snapshot, or just recorded).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeName))]
    public partial bool IsAutonomous { get; private set; }

    /// <summary>The harness's word for the switch (scene report): <c>guided</c>, <c>autonomous</c>, or empty without a lane.</summary>
    public string ModeWord => !Lane.HasLane ? string.Empty : IsAutonomous ? "autonomous" : "guided";

    /// <summary>Narrator's name for the switch's group: "How this feature runs: Guided".</summary>
    public string ModeName => AutonomyText.ModeName(IsAutonomous);

    /// <summary>Withdrawing the consent failed (no frame): the plain line under the header, the code beside; null otherwise.</summary>
    [ObservableProperty]
    public partial PresentationError? ModeProblem { get; private set; }

    /// <summary>The harness's word for the dialog: null when closed, else <c>autonomous-consent</c> or its identity state.</summary>
    public string? ConsentScene => !Consent.IsOpen ? null : Consent.Identity switch
    {
        IdentityCheck.Checking => "consent-checking",
        IdentityCheck.Missing => "consent-identity-missing",
        IdentityCheck.Unreadable => "consent-git-unreadable",
        _ => "autonomous-consent",
    };
    [ObservableProperty]
    public partial BoardHostState State { get; private set; } = BoardHostState.Opening;

    [ObservableProperty]
    public partial bool ShowSkeleton { get; private set; }

    [ObservableProperty]
    public partial string Subtitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProjectName { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial StateErrorCard? ErrorCard { get; private set; }

    /// <summary>The coded error when nothing could be read (<see cref="BoardHostState.Failed"/>).</summary>
    [ObservableProperty]
    public partial PresentationError? Failure { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewFeatureCommand))]
    public partial bool CanCreateFeature { get; private set; }

    /// <summary>The active feature's lane (frames 2 and 5); <see cref="LaneViewModel.HasLane"/> is false when none is active.</summary>
    public LaneViewModel Lane { get; } = new();

    /// <summary>Content with no active feature and nothing damaged: "No feature is running" (slice S6).</summary>
    [ObservableProperty]
    public partial bool ShowNoFeature { get; private set; }

    [ObservableProperty]
    public partial string NoFeatureBody { get; private set; } = string.Empty;

    /// <summary>Content: In line and Ideas below the lane.</summary>
    [ObservableProperty]
    public partial bool ShowLists { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueue), nameof(ListsSideBySide))]
    public partial IReadOnlyList<QueueRow> Queue { get; private set; } = [];

    [ObservableProperty]
    public partial string QueueCaption { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIdeas), nameof(ListsSideBySide))]
    public partial IReadOnlyList<IdeaRow> Ideas { get; private set; } = [];

    /// <summary>The lane's digest for the harness's report (<see cref="LaneViewModel.Digest"/>); changes on every move.</summary>
    [ObservableProperty]
    public partial string Digest { get; private set; } = string.Empty;

    public bool HasQueue => Queue.Count > 0;

    /// <summary>M3-23: the header line when the intake panel appears or goes between reloads (the read ends later).</summary>
    public void UseSubtitle(string subtitle) => Subtitle = subtitle;

    public bool HasIdeas => Ideas.Count > 0;

    /// <summary>M3-22d (gap4/BoardStopped): with both lists empty, In line and Ideas share one row under the lane.</summary>
    public bool ListsSideBySide => !HasQueue && !HasIdeas;

    /// <param name="needsYou">The shell's Needs-you count, so the header says what the badge says (M3-10).</param>
    /// <param name="subtitle">M3-23: the intake panel's header ("ledgerly · new to Kodemancer") in place of the Board's own.</param>
    public void Apply(ProjectView? project, bool skeleton, DateTimeOffset now, int? needsYou = null, string? subtitle = null)
    {
        if (project is null)
            return;
        ProjectName = project.Name;
        _root = project.Root;
        ApplyRun(project);
        Subtitle = subtitle ?? BoardHeader.Subtitle(project, needsYou);
        State = project.Phase switch
        {
            ProjectPhase.Opening => BoardHostState.Opening,
            ProjectPhase.Failed when project.Snapshot is null => BoardHostState.Failed,
            _ when project.Snapshot is { HasDeliveryFolder: false } => BoardHostState.NewProject,
            _ => BoardHostState.Content,
        };
        ShowSkeleton = State == BoardHostState.Opening && skeleton;
        ErrorCard = State == BoardHostState.Content ? StateErrorCard.For(project) : null;
        Failure = State == BoardHostState.Failed ? project.Error : null;
        CanCreateFeature = State is BoardHostState.NewProject or BoardHostState.Content;
        ApplyContent(State == BoardHostState.Content ? project.Snapshot : null, ErrorCard is null, now);
    }

    /// <summary>
    /// The lists show whenever the project was read; the lane and the no-feature panel only without a damaged state file
    /// (S7 leaves the lane out instead of guessing).
    /// </summary>
    private void ApplyContent(ProjectSnapshot? snapshot, bool laneReadable, DateTimeOffset now)
    {
        _content = (snapshot, laneReadable, now); // M3-22h: read again when a delivered hold ends
        var active = laneReadable ? snapshot?.Active : null;
        var paused = snapshot?.Paused == true;
        // M3-22d (gap4/BoardStopped): with no feature active, a feature that stopped on its own keeps its lane (read-only).
        var stopped = laneReadable && snapshot is not null ? StoppedLaneDisplay.Pick(active, snapshot.Parked) : null;
        _baseLane = active is not null ? Hosted(BoardDisplay.Lane(active, paused), active, paused)
            : stopped is not null ? StoppedLaneDisplay.Lane(stopped) : null;
        var holding = HoldDelivered(); // M3-22h (DeliveredTransition): the delivered lane stays until the report or the banner
        Lane.Apply(WithFinal(_baseLane)); // M3-22h: the final-check panel and its running line
        UseWorkingLane(active); // M3-22j: who is working on the card in flight
        IsAutonomous = Lane.HasLane && Lane.Display.Autonomous && !Lane.Display.Stopped;
        // The dialog is about one feature: another feature (or none) on the lane closes it unanswered.
        if (Consent.IsOpen && (!Lane.HasLane || Lane.Display.SpecId != Consent.SpecId || Lane.Display.Stopped))
            Consent.Cancel();
        ShowNoFeature = laneReadable && snapshot is { Active: null } && stopped is null && !holding;
        NoFeatureBody = snapshot is null ? string.Empty : BoardDisplay.NoFeatureBody(snapshot.Queue);
        ShowLists = snapshot is not null;
        Queue = snapshot is null ? [] : BoardDisplay.Queue(snapshot.Queue);
        ApplyAutonomy(snapshot, active, stopped);
        QueueCaption = stopped is not null ? BoardText.InLineStoppedLane : BoardDisplay.QueueCaption(active, paused, Parked.Count > 0);
        Ideas = snapshot is null ? [] : WithPlanning(BoardDisplay.Ideas(snapshot.Ideas, now));
        Digest = Lane.Digest;
        ApplyFinish(snapshot); // M3-13
    }

    [RelayCommand(CanExecute = nameof(CanCreateFeature))]
    private void NewFeature() => _newFeature();

    [RelayCommand]
    private void OpenStateFolder()
    {
        if (ErrorCard is { } card)
            _launcher.OpenFolder(card.Folder);
    }

    /// <summary>Autonomous on the switch: opens the consent dialog for the active feature (nothing changes until it is accepted).</summary>
    [RelayCommand]
    private Task ChooseAutonomous()
    {
        if (IsAutonomous || Consent.IsOpen || !Lane.HasLane || Lane.Display.Stopped || _root is null)
            return Task.CompletedTask;
        ModeProblem = null;
        return Consent.OpenAsync(_root, Lane.Display);
    }

    /// <summary>
    /// Guided on the switch while Autonomous: withdraws the feature's consent at once, no dialog (the frame's "switch back to
    /// Guided"); work in progress is kept. A failed save keeps Autonomous and says why. M3-15: under the project's yes the
    /// feature is marked Guided (<see cref="AutonomyConsents.ChooseGuided"/>), so the switch never does nothing.
    /// </summary>
    [RelayCommand]
    private void ChooseGuided()
    {
        if (!IsAutonomous || !Lane.HasLane || Lane.Display.Stopped || _root is null)
            return;
        var withdrawn = AutonomyConsents.ChooseGuided(new DeliveryPaths(_root), Lane.Display.SpecId);
        if (withdrawn is not null)
        {
            ModeProblem = new PresentationError(withdrawn.Code, withdrawn.Detail);
            return;
        }
        ModeProblem = null;
        IsAutonomous = false;
    }

    /// <summary>M3-14: In line's "Open" (the feature's plan in Conversation); set by the shell.</summary>
    public Action<string>? OpenFeature { get; set; }

    /// <summary>M3-14: an idea's "Plan this" (the planner starts on it in Conversation); set by the shell.</summary>
    public Action<string>? PlanIdea { get; set; }

    /// <summary>M3-12: a lane card opened (click or Enter): its task on the Review page; set by the shell.</summary>
    public Action<Review.ReviewTarget>? OpenReview { get; set; }

    /// <summary>M3-12: opens a lane card's task in Review when the page has something for it (<see cref="CardDisplay.Reviewable"/>).</summary>
    public bool OpenCard(string taskId)
    {
        if (!Lane.HasLane || Lane.Cards.FirstOrDefault(c => c.Key == taskId) is not { Display.Reviewable: true })
            return false;
        OpenReview?.Invoke(new Review.ReviewTarget(Lane.Display.SpecId, taskId));
        return OpenReview is not null;
    }

    /// <summary>"Open" on an In line row.</summary>
    public void OpenRow(string specId) => OpenFeature?.Invoke(specId);

    /// <summary>
    /// Why "Plan this" is off, one line above the ideas: no AI service, or another plan is being worked on (one call at a
    /// time); empty when the ideas can be planned.
    /// </summary>
    [ObservableProperty]
    public partial string PlanBlocked { get; private set; } = string.Empty;

    /// <summary>M3-14: the shell says whether an idea can be planned now; the idea cards follow.</summary>
    public void SetPlanning(bool needsService, bool busy)
    {
        var reason = needsService ? ConversationText.PlanThisNeedsService : busy ? ConversationText.PlanThisBusy : string.Empty;
        if (reason == PlanBlocked)
            return;
        PlanBlocked = reason;
        Ideas = WithPlanning(Ideas);
    }

    private List<IdeaRow> WithPlanning(IEnumerable<IdeaRow> rows) => rows.Select(r => r with { CanPlan = PlanBlocked.Length == 0 }).ToList();

    /// <summary>"Plan this" on an idea card (nothing while it is off: the reason is on screen).</summary>
    public void PlanIdeaRow(string specId)
    {
        if (PlanBlocked.Length == 0)
            PlanIdea?.Invoke(specId);
    }

    /// <summary>The page is left or the window wants the dialog gone: closes it unanswered.</summary>
    public void CloseDialogs() => Consent.Cancel();

    private void OnConsentClosed(bool accepted)
    {
        if (accepted)
        {
            ModeProblem = null;
            IsAutonomous = true; // the feed reloads the file a moment later and reads the same
        }
    }
}
