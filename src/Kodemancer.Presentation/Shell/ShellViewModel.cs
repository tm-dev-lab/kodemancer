using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Watch;

namespace Kodemancer.Presentation.Shell;

/// <summary>The shell's pages. Start is first run and Open project (S1-S3b); the others are the navigation's items.</summary>
public enum ShellPage
{
    Start,
    Conversation,
    Board,
    Review,
    Settings,

    /// <summary>M3-10: everything that waits for the human (gap1/NeedsYou), Ctrl+4 and the navigation's card.</summary>
    NeedsYou,

    /// <summary>M3-11: one host-setup step (gap1/HostSetupCopy), from its Needs-you panel or a stopped feature's row.</summary>
    HostSetup,
}

/// <summary>
/// M3-05: the window's view model: title bar (project, branch, status chip), navigation (pages, the Board badge, the
/// Needs-you card), the open project and its live feed (M3-04), the start screen and the Board host. Opening a project
/// never needs a model (owner, 2026-12-10). Feed changes arrive on a timer thread and are marshalled through
/// <see cref="IUiDispatcher"/>. M3-07 adds the in-process runner (<c>ProjectSession</c>) behind the same project slot.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    private readonly ShellServices _services;
    private readonly LaunchOptions _options;
    private readonly Stack<ShellPage> _history = new();
    private BoardFeed? _feed;
    private ITimer? _skeletonTimer;
    private bool _skeleton;
    private int _openGeneration;
    private AppPreferences _saved;

    public ShellViewModel(ShellServices services, LaunchOptions options, AppPreferences preferences)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _saved = preferences ?? throw new ArgumentNullException(nameof(preferences));
        Preferences = _saved.With(options);
        Start = new StartViewModel(new StartActions(() => OpenProjectCommand.ExecuteAsync(null), OpenPathAsync,
            () => Navigate(ShellPage.Settings)), services);
        Board = new BoardHostViewModel(services.Launcher, OpenNewFeature,
            new AutonomyConsentViewModel(services.Processes, services.Time), () => TogglePauseCommand.Execute(null),
            new RaiseLimitViewModel(services.Time, services.ContinueWait))
        {
            OpenFeature = OpenFeature,
            PlanIdea = PlanIdea,
            OpenReview = OpenReview, // M3-12
        };
        Conversation = new ConversationViewModel(services.Planner, services.Connections, services.Launcher, services.Dispatcher,
            new ConversationActions(() => Navigate(ShellPage.Board), () => Navigate(ShellPage.Settings), OpenNewFeature),
            new AutonomyConsentViewModel(services.Processes, services.Time))
        {
            SettingsCapFor = root => SettingsCap(root)(), // M3-15 review F-01
        };
        NewFeature = new NewFeatureViewModel(services.Connections, services.Time, StartPlanningAsync, () => { });
        Conversation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ConversationViewModel.Scene))
            {
                OnPropertyChanged(nameof(IsModalOpen));
                OnPropertyChanged(nameof(SceneState));
            }
            else if (e.PropertyName is nameof(ConversationViewModel.IsBusy))
            {
                SyncPlanning();
            }
        };
        NewFeature.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NewFeatureViewModel.IsOpen))
                OnPropertyChanged(nameof(SceneState));
        };
        Board.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(BoardHostViewModel.ConsentScene))
            {
                OnPropertyChanged(nameof(IsModalOpen));
                OnPropertyChanged(nameof(SceneState));
            }
        };
        SetUpRuns();
        SetUpNeedsYou();
        SetUpHostSetup(); // M3-11
        SyncPlanning();
        Chip = TitleChip.None;
        NeedsYou = NeedsYouSummary.Nothing;
        Pause = PauseControl.Hidden;
    }

    public StartViewModel Start { get; }

    public BoardHostViewModel Board { get; }

    /// <summary>M3-14: the Conversation page (frame 1): the planner, its questions and the proposed feature.</summary>
    public ConversationViewModel Conversation { get; }

    /// <summary>M3-14: the Board's New feature flyout (gap2/NewFeature).</summary>
    public NewFeatureViewModel NewFeature { get; }

    /// <summary>Theme and the reduced-motion switch for this run (saved preference, then the command line).</summary>
    [ObservableProperty]
    public partial AppPreferences Preferences { get; private set; }

    /// <summary>
    /// The reduced-motion switch (Settings): cross-fades instead of movement from now on, saved for the next start.
    /// Windows' own "Animation effects" off reduces motion too, whatever this says (<see cref="MotionCatalog.IsReduced"/>).
    /// A failed save keeps the switch for this run and returns the coded error.
    /// </summary>
    public Result<bool, PresentationError> SetReducedMotion(bool reduced)
    {
        Preferences = Preferences with { ReducedMotion = reduced };
        _saved = _saved with { ReducedMotion = reduced };
        return _saved.Save(_services.DataDir);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneState))]
    public partial ShellPage Page { get; private set; } = ShellPage.Start;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProject), nameof(TitleProject), nameof(SceneState))]
    public partial ProjectView? Project { get; private set; }

    /// <summary>The checked-out branch (the title bar's <c>main</c>); null when detached or unknown.</summary>
    [ObservableProperty]
    public partial string? Branch { get; private set; }

    [ObservableProperty]
    public partial TitleChip Chip { get; private set; }

    [ObservableProperty]
    public partial NeedsYouSummary NeedsYou { get; private set; }

    public bool HasProject => Project is not null;

    /// <summary>A dialog covers the page (S3b, or M3-24's consent): only Esc acts, and focus stays inside it.</summary>
    public bool IsModalOpen => Start.IsCreateGitOpen || Board.Consent.IsOpen || Conversation.Consent.IsOpen || SettingsConsentOpen
        || CloseRunning.IsOpen;

    /// <summary>The title bar's second word: the project name, or "No project open" (S1).</summary>
    public string TitleProject => Project?.Name ?? ShellText.NoProjectOpen;

    /// <summary>
    /// A stable word for what is on screen, read by the UI-test harness to know a scene has settled (e.g.
    /// <c>board:new-project</c>, <c>start:not-git</c>). Not shown and not read by Narrator.
    /// </summary>
    public string SceneState => CloseRunning.Word is { } closing ? "close:" + closing : Page switch
    {
        ShellPage.Start when Start.IsCreateGitOpen => Start.IdentityMissing ? "start:identity-missing"
            : Start.CommitPending ? "start:commit-pending" : "start:create-git",
        ShellPage.Start when Start.Failure is { } f => f.Code switch
        {
            ShellCodes.NotAGitRepository => "start:not-git",
            ShellCodes.InsideGitRepository => "start:inside-git",
            _ => "start:folder-not-found",
        },
        ShellPage.Start => Start.RecentLoaded ? "start" : "start:reading",
        ShellPage.Board when Board.ConsentScene is { } consent => "board:" + consent,
        ShellPage.Board when NewFeature.IsOpen => "board:new-feature",
        ShellPage.Board => Board.State switch
        {
            BoardHostState.Opening => Board.ShowSkeleton ? "board:loading" : "board:opening",
            BoardHostState.NewProject => "board:new-project",
            BoardHostState.Failed => "board:failed",
            _ when Board.ErrorCard is not null => "board:error",
            _ => Board.ShowNoFeature ? "board:no-feature" : "board:content",
        },
        ShellPage.Conversation => "conversation:" + Conversation.Scene,
        ShellPage.Settings => SettingsScene,
        ShellPage.NeedsYou => "needs-you:" + Waits.Word,
        ShellPage.HostSetup => "host-setup:" + (HostSetup?.Word ?? "none"), // M3-11
        ShellPage.Review => Review.SceneWord, // M3-12
        _ => Page.ToString().ToLowerInvariant(),
    };

    /// <summary>Whether a navigation item can be chosen: the project pages need an open project (S1 draws them disabled).</summary>
    public bool CanNavigate(ShellPage page) => page is ShellPage.Settings or ShellPage.Start || (HasProject && (page != ShellPage.HostSetup || HostSetup is not null));

    /// <summary>Opens the start screen, or <see cref="LaunchOptions.Path"/> when the app was started with a folder.</summary>
    public Task InitializeAsync() => _options.Path is { } path ? OpenPathAsync(path) : Start.RefreshAsync();

    [RelayCommand]
    private async Task OpenProject()
    {
        var picked = await _services.Picker.PickFolderAsync().ConfigureAwait(true);
        if (picked is not null)
            await OpenPathAsync(picked).ConfigureAwait(true);
    }

    /// <summary>Opens a folder: a repository opens on the Board (with or without <c>.kodemancer</c>), anything else shows why on the start screen.</summary>
    public async Task OpenPathAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (AskBeforeLeaving(() => _ = OpenPathAsync(path)))
            return; // M3-28: a live run stops at a safe point first (gap1/CloseRunning); the folder opens after
        var check = ProjectOpener.Check(path);
        if (check != FolderCheck.Repository)
        {
            CloseProject();
            Start.ShowFailure(Path.GetFullPath(path), check);
            SetPage(ShellPage.Start, remember: false);
            OnPropertyChanged(nameof(SceneState));
            await Start.RefreshAsync().ConfigureAwait(true);
            return;
        }
        await OpenRepositoryAsync(Path.GetFullPath(path)).ConfigureAwait(true);
    }

    private async Task OpenRepositoryAsync(string root)
    {
        CloseProject();
        Start.ClearFailure();
        var generation = ++_openGeneration;
        var name = ProjectOpener.FolderName(root);
        Branch = HeadBranch(root);
        Show(new ProjectView(name, root, ProjectPhase.Opening, null, null));
        SetPage(ShellPage.Board, remember: false);
        // A failed save of the recent list does not stop the open; the list is advisory.
        _ = new RecentProjectsStore(_services.DataDir).Add(root, _services.Time.GetLocalNow());
        _skeletonTimer = _services.Time.CreateTimer(_ => _services.Dispatcher.Post(() =>
        {
            if (generation != _openGeneration || Project?.Phase != ProjectPhase.Opening)
                return;
            _skeleton = true;
            Show(Project);
        }), null, MotionCatalog.SkeletonDelay, Timeout.InfiniteTimeSpan);
        if (_options.HoldLoading)
            return;
        var feed = _services.Feeds(root, Caps.Snapshot(root)); // M3-28: the same cap source as the hosted run
        _feed = feed;
        OpenSpend(root, generation); // M3-09: the live spend, apart from the Board's full reread
        feed.Changed += state => _services.Dispatcher.Post(() =>
        {
            if (generation == _openGeneration)
                Apply(name, root, state);
        });
        await Task.Run(feed.Start).ConfigureAwait(true);
        await StartSpendAsync(generation).ConfigureAwait(true);
        if (generation == _openGeneration)
            await _runs.OpenAsync(root).ConfigureAwait(true); // M3-28: the session; nothing starts (owner), Continue offers it
    }

    private void Apply(string name, string root, BoardState state)
    {
        var phase = state.Snapshot is null && state.Error is not null ? ProjectPhase.Failed : ProjectPhase.Ready;
        if (state.Snapshot is { } s)
            Branch = s.Branch;
        SeeSnapshot(state.Snapshot);
        SeeSpendSnapshot(root, state); // M3-09: before it is drawn, so a good full read wins over a failing tail's older totals
        Show(new ProjectView(name, root, phase, state.Snapshot, state.Error));
        FollowSpend(state.Snapshot);
    }

    private void Show(ProjectView? project)
    {
        project = WithLiveSpend(WithRun(project));
        Project = project;
        Pause = PauseControl.For(project);
        Chip = TitleChip.For(project);
        Waits.Apply(project, _runs.Approvals);
        NeedsYou = NeedsYouSummary.For(project, Waits.Items); // M3-10: one list for the badge, the card and the header
        Board.Apply(project, _skeleton, _services.Time.GetLocalNow(), Waits.Count);
        Conversation.Follow(project?.Root, project?.Snapshot, project?.Phase == ProjectPhase.Opening, _skeleton);
        Review.Follow(project?.Root, project?.Snapshot); // M3-12
        FollowHostSetup(); // M3-11
        if (project is null)
            NewFeature.Close();
        OnPropertyChanged(nameof(SceneState));
    }

    /// <summary>Closes the open project (its feed stops); the start screen comes back.</summary>
    public void CloseProject()
    {
        _openGeneration++;
        _feed?.Dispose();
        _feed = null;
        CloseSpend();
        _skeletonTimer?.Dispose();
        _skeletonTimer = null;
        _skeleton = false;
        Branch = null;
        Board.CloseDialogs();
        _ = _runs.CloseCurrentAsync(); // a live run went through the close dialog first; a session still being created is dropped (F-01)
        Show(null);
    }

    [RelayCommand]
    public void Navigate(ShellPage page)
    {
        if (!CanNavigate(page) || page == Page)
            return;
        SetPage(page, remember: true);
        if (page == ShellPage.Start)
            _ = Start.RefreshAsync();
    }

    /// <summary>Alt+Left (S11): the previous page.</summary>
    [RelayCommand]
    private void GoBack()
    {
        while (_history.Count > 0)
        {
            var previous = _history.Pop();
            if (CanNavigate(previous))
            {
                SetPage(previous, remember: false);
                return;
            }
        }
    }

    private void SetPage(ShellPage page, bool remember)
    {
        if (page != ShellPage.Board)
        {
            Board.CloseDialogs(); // the consent dialog belongs to the Board; leaving the page closes it unanswered
            NewFeature.Close();
        }
        if (page != ShellPage.Conversation)
            Conversation.Consent.Cancel();
        if (remember && page != Page)
            _history.Push(Page);
        Page = page;
        if (page == ShellPage.Board)
            SyncPlanning(); // an AI service may have been set up in Settings
    }

    /// <summary>
    /// M3-14: one plan at a time. While a planner call or an approval runs, Start planning and "Plan this" are off with the
    /// reason, so a request is never dropped; without an AI service "Plan this" says so, as Start planning does.
    /// </summary>
    private void SyncPlanning()
    {
        NewFeature.PlannerBusy = Conversation.IsBusy;
        Board.SetPlanning(_services.Connections.Count() == 0, Conversation.IsBusy);
    }

    /// <summary>New feature (the Board's button, Ctrl+N, Conversation's empty state): the Board's flyout opens (gap2/NewFeature).</summary>
    private void OpenNewFeature()
    {
        if (Project is not { } project)
            return;
        Navigate(ShellPage.Board);
        NewFeature.Open(project.Root, project.Snapshot?.Active is not null);
        SyncPlanning();
    }

    /// <summary>"Start planning": Conversation opens on the new feature and the planner starts on the request.</summary>
    private Task StartPlanningAsync(string root, string specId, string request)
    {
        // Start planning is off while a plan is worked on; a request that slips in still lands on its feature, kept with
        // "Planning stopped" and Continue planning (never dropped: the flyout has already handed it on).
        Navigate(ShellPage.Conversation);
        return Conversation.StartNewAsync(root, specId, request);
    }

    /// <summary>In line's "Open": the feature's plan in Conversation.</summary>
    private void OpenFeature(string specId)
    {
        if (Project is not { } project)
            return;
        Navigate(ShellPage.Conversation);
        _ = Conversation.OpenAsync(project.Root, specId);
    }

    /// <summary>An idea's "Plan this": Conversation opens on it and the planner starts with its title as the request.</summary>
    private void PlanIdea(string specId)
    {
        if (Project is not { } project || Conversation.IsBusy)
            return; // busy: not reached, "Plan this" is off with the reason
        Navigate(ShellPage.Conversation);
        _ = Conversation.PlanIdeaAsync(project.Root, specId);
    }

    public void Dispose()
    {
        _openGeneration++; // review F-01: an open still in flight neither draws nor starts a run after the window closed
        Conversation.Dispose();
        Waits.Dispose();
        _review?.Dispose();
        HostSetup?.Dispose(); // M3-11: a check in flight is cancelled
        _ = _runs.DisposeAsync().AsTask(); // nothing live: the window closes only after the run stopped (RequestWindowClose)
        _feed?.Dispose();
        CloseSpend();
        _skeletonTimer?.Dispose();
    }
}
