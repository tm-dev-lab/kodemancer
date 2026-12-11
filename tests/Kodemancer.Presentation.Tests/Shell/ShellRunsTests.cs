using System.Diagnostics;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-28: the shell hosts the project's run. The real Hosting composition behind <see cref="ProjectSession"/>, the keyed fake
/// model of the exit eval (never a real provider), the real snapshot reader with a manual watch, a queued "UI thread".
/// </summary>
public sealed partial class ShellRunsTests : IAsyncLifetime, IDisposable
{
    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();
    private readonly ManualWatch _watch = new();
    private readonly string _data = Directory.CreateTempSubdirectory("km-shell-runs-").FullName;
    private readonly List<BoardFeed> _feeds = [];
    private ShellViewModel? _shell;

    private ShellViewModel Shell(IPlanner? planner = null, decimal? spendCap = null, Core.Catalog.ModelCatalog? catalogInForce = null,
        Func<string, ProjectSessionOptions, ProjectSession>? sessions = null, RecordingRunner? processes = null, bool askForIdentity = false)
    {
        var host = _box.Host();
        var catalog = new AppCatalog(new CatalogService(null, () => new SettingsServices.RefusingHandler(), snapshot: catalogInForce));
        var services = new ShellServices(_ui, new FakePicker(), new FakeClipboard(), new FakeLauncher(), new FakeConnections(1),
            processes ?? new RecordingRunner(), TimeProvider.System, _data, Feed)
        {
            AskForIdentity = askForIdentity,
            SpendFeeds = (root, time) => new LiveSpendFeed(root, _watch, time) { Background = work => work() }, // M3-09: the manual watch, not the file system's; reads inline
            Runs = host,
            Sessions = sessions ?? ((root, options) => new ProjectSession(root, options)),
            Planner = planner ?? NoPlanner.Instance,
            Settings = new SettingsServices(host, catalog,
                (c, m, _, _) => Task.FromResult(new Hosting.KeyTestResult(c.Id, m, Hosting.KeyTestStatus.Failed, "not_configured")), _box.ConfigPath),
        };
        _shell = new ShellViewModel(services, LaunchOptions.Default with { SpendCapUsd = spendCap }, new AppPreferences());
        return _shell;
    }

    private BoardFeed Feed(string root, SnapshotOptions options)
    {
        var feed = new BoardFeed(root, () => ProjectSnapshotReader.Read(root, options), _watch, TimeProvider.System, TimeSpan.FromMilliseconds(20));
        _feeds.Add(feed);
        return feed;
    }

    private Task Settle(Func<bool> done, string what) => _ui.DrainUntil(done, what);

    /// <summary>Nothing runs: the session was never started, or its last run ended.</summary>
    private static bool Quiet(ShellViewModel shell) =>
        shell.Runs.Session?.Status.Phase is SessionPhase.NotOpened or SessionPhase.Idle && !shell.Runs.View.IsLive;

    /// <summary>Opens the project and clicks the Board's Continue once it is offered (owner: opening starts nothing, M3-28).</summary>
    private async Task OpenAndContinue(ShellViewModel shell)
    {
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue, "Continue offered");
        shell.Board.ContinueCommand.Execute(null);
    }

    /// <summary>The run of <paramref name="spec"/> completed and the UI thread has drawn its end (the view follows the events in order).</summary>
    private static bool Ended(ShellViewModel shell, string spec) =>
        shell.Runs.Session?.Status is { Phase: SessionPhase.Idle, LastReport.End: RunEnd.Completed } s && s.SpecId == spec
        && shell.Runs.View.Activity == RunActivity.None;

    /// <summary>Owner (M3-28): opening a project never starts spending by itself; Continue does.</summary>
    [Fact]
    public async Task OpenProject_AnApprovedFeature_StartsNothing_ContinueBuildsIt()
    {
        _box.Approve("021");
        var stateBefore = File.ReadAllBytes(_box.Paths.StateFile("021"));
        var shell = Shell();
        var words = new List<string>();
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.RunWord))
                words.Add(shell.RunWord);
        };

        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Board.ShowContinue, "Continue offered");
        await Task.Delay(200);
        _ui.Drain();
        Assert.True(Quiet(shell));
        Assert.Equal(SessionPhase.NotOpened, shell.Runs.Session!.Status.Phase); // never launched
        Assert.Equal("ready", shell.RunWord);
        Assert.Equal(RunText.ReadyToGoOn(null), shell.Board.ContinueText); // nothing active: an approved feature in line
        Assert.Equal(stateBefore, File.ReadAllBytes(_box.Paths.StateFile("021")));
        Assert.False(_box.AnyLockLive());

        shell.Board.ContinueCommand.Execute(null);
        Assert.False(shell.Board.ShowContinue);
        await Settle(() => Ended(shell, "021"), "021 delivered");

        Assert.All(_box.State("021").Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
        Assert.Contains("building", words);
        Assert.False(_box.AnyLockLive());
    }

    [Fact]
    public async Task ApprovePlan_NothingBuilding_StartsAtOnce_YouApproveThePlanThenItRuns()
    {
        var planner = new ApprovingPlanner(_box);
        var shell = Shell(planner);
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => Quiet(shell) && shell.Project?.Snapshot is not null, "the session quiet with nothing approved");
        Assert.False(shell.Board.ShowContinue); // nothing to go on
        Assert.Equal(RunActivity.None, shell.Runs.View.Activity);

        var opened = shell.Conversation.OpenAsync(_box.Root, "021"); // it posts to the UI thread: drained here
        await _ui.DrainUntil(opened, "the plan opened");
        await opened;
        Assert.True(shell.Conversation.ApproveCommand.CanExecute(null), "Approve plan is off: " + shell.Conversation.ApproveReason);
        var approving = shell.Conversation.ApproveCommand.ExecuteAsync(null);
        await Settle(() => Ended(shell, "021"), "021 delivered after approval");
        await approving;

        Assert.Equal(["021"], planner.Approved);
        Assert.Equal(ShellPage.Board, shell.Page);
    }

    [Fact]
    public async Task ApprovePlan_WhileAnotherBuilds_WaitsForItsTurnThenRuns()
    {
        _box.Approve("021");
        _box.Gate.Arm(); // 021's first model call holds
        var shell = Shell();
        await OpenAndContinue(shell);
        await _box.Gate.Entered;
        _ui.Drain();
        Assert.Equal("021", shell.Runs.Session!.Status.SpecId);

        _box.Approve("022");
        shell.Runs.Kick(); // what approving does: 021 is live, so 022 waits in line
        Assert.Equal(SessionPhase.Running, shell.Runs.Session.Status.Phase);
        Assert.Equal("021", shell.Runs.Session.Status.SpecId);

        _box.Gate.Open();
        await Settle(() => Ended(shell, "022"), "022 delivered after 021");
        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status);
    }

    [Fact]
    public async Task CommandLineRun_InProgress_ShowsAsSuchStartsNothing_ThenContinueGoesOn_M2_29()
    {
        await LeaveInProgress("021");
        var held = HoldAsAnotherProcess("021");
        var shell = Shell();

        await shell.OpenPathAsync(_box.Root);
        await Settle(() => shell.Runs.View.Activity == RunActivity.Elsewhere, "the command-line run shown");

        Assert.True(shell.Project!.Snapshot!.Active!.RunElsewhere);
        Assert.Equal(ShellText.Building, shell.Chip.Text);
        Assert.Equal(RunText.FromCommandLine, shell.Board.Lane.Display.RunNote);
        Assert.NotEqual(SessionPhase.Running, shell.Runs.Session!.Status.Phase); // no second run
        shell.Runs.Kick();
        Assert.NotEqual(SessionPhase.Running, shell.Runs.Session.Status.Phase);

        held.Dispose(); // the command line's run ended: nothing chains into the app's queue by itself (owner, M3-28)
        _watch.Raise(_box.Paths.LockFile("021"));
        await Settle(() => shell.Board.ShowContinue, "Continue offered once the command line let go");
        Assert.True(Quiet(shell));
        Assert.Equal(RunText.ReadyToGoOn(shell.Project!.Snapshot!.Active!.Title), shell.Board.ContinueText);
        shell.Board.ContinueCommand.Execute(null);
        await Settle(() => Ended(shell, "021"), "021 resumed in the app on Continue");
        Assert.All(_box.State("021").Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status));
    }

    [Fact]
    public async Task Pause_HostedRun_StopsAtASafePoint_ResumeGoesOn_M3_24()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var shell = Shell();
        await OpenAndContinue(shell);
        await _box.Gate.Entered;
        await Settle(() => shell.Pause.State == PauseState.Pause && shell.Project?.Snapshot is not null, "Pause offered");

        shell.TogglePauseCommand.Execute(null);
        await Settle(() => shell.Runs.Session!.Status.Phase == SessionPhase.Idle && shell.Runs.View.Activity == RunActivity.None, "the run stopped at its safe point");
        Assert.True(ProjectPause.IsPaused(_box.Paths));
        Assert.True(shell.Runs.Session!.Status.Paused);
        Assert.Equal(RunActivity.None, shell.Runs.View.Activity); // a pause is never a failure
        Assert.False(_box.AnyLockLive());
        await Settle(() => shell.Pause.State == PauseState.Resume, "Resume offered");

        shell.TogglePauseCommand.Execute(null);
        await Settle(() => Ended(shell, "021"), "021 delivered after Resume");
        Assert.False(ProjectPause.IsPaused(_box.Paths));
    }

    [Fact]
    public async Task CloseWindow_WhileBuilding_AsksFirst_ThenClosesAtASafePoint()
    {
        _box.Approve("021");
        _box.Gate.Arm();
        var shell = Shell();
        var canClose = 0;
        shell.WindowCanClose += () => canClose++;
        await OpenAndContinue(shell);
        await _box.Gate.Entered;
        _ui.Drain();

        Assert.False(shell.RequestWindowClose());
        _ui.Drain();
        Assert.True(shell.CloseRunning.IsOpen);
        Assert.Equal("close:close-running", shell.SceneState);
        Assert.True(shell.IsModalOpen);

        shell.CloseRunning.KeepWorkingCommand.Execute(null);
        _ui.Drain();
        Assert.False(shell.CloseRunning.IsOpen);
        Assert.Equal(SessionPhase.Running, shell.Runs.Session!.Status.Phase);

        Assert.False(shell.RequestWindowClose());
        shell.CloseRunning.CloseWhenSafeCommand.Execute(null);
        _ui.Drain();
        Assert.True(shell.CloseRunning.IsFinishing || canClose == 1); // the cancelled call can reach its safe point within the drain
        await Settle(() => canClose == 1, "the window allowed to close");
        Assert.False(shell.CloseRunning.IsOpen);
        Assert.False(_box.AnyLockLive());
        Assert.True(shell.RequestWindowClose()); // nothing runs any more
    }

    [Fact]
    public async Task CloseWindow_NothingBuilding_ClosesAtOnce()
    {
        var shell = Shell();
        await shell.OpenPathAsync(_box.Root);
        await Settle(() => Quiet(shell), "quiet");

        Assert.True(shell.RequestWindowClose());
        Assert.False(shell.CloseRunning.IsOpen);
    }

    [Fact]
    public async Task RunCannotStart_ShowsTheCodedLineAndTryAgain()
    {
        _box.Approve("021");
        File.WriteAllText(_box.ConfigPath, "{ not json"); // the config cannot be read: the run cannot be composed
        var shell = Shell();
        await OpenAndContinue(shell);
        await Settle(() => shell.Runs.View.Activity == RunActivity.Failed, "the failed start shown");

        Assert.NotNull(shell.Board.RunProblem);
        Assert.Equal(RunText.NotStarted(shell.Board.RunProblem!.Code), shell.Board.RunProblemText);
        Assert.Equal(RunText.CouldNotStart, shell.Chip.Text);
        Assert.Equal(ChipKind.Error, shell.Chip.Kind);
    }

    [Fact]
    public async Task HostedRun_UsesTheAppsLiveCatalog_M3_27()
    {
        _box.Approve("021");
        var shell = Shell(catalogInForce: Core.Catalog.ModelCatalog.Empty); // the app's catalog knows no model at all

        await OpenAndContinue(shell);
        await Settle(() => Ended(shell, "021"), "021 delivered");

        // The receipts' price sources come from the catalog the run was given: the app's, not the bundled snapshot.
        var prices = PriceLog.Read(_box.Paths.PriceFile("021"));
        Assert.NotEmpty(prices);
        Assert.All(prices, p => Assert.False(p.Priced));
    }

    [Fact]
    public async Task CommandWaitsForAnAnswer_TheRunSaysWaitingForYou_NothingIsDenied()
    {
        _box.Approve("021");
        _box.Override = request =>
        {
            var key = Testing.Fakes.FakeKey.From(request);
            return key is { Role: Testing.Fakes.FakeRole.Executor, TaskId: "T1" } && !key.Calls.Contains("run_command")
                ? SessionSandbox.Call("run_command", new { command = "make seed-database" })
                : null;
        };
        var shell = Shell();
        await OpenAndContinue(shell);
        await Settle(() => shell.Runs.View.Activity == RunActivity.WaitingForYou && shell.Project?.Snapshot?.Active is not null,
            "the run waiting for an answer");

        Assert.Equal(BoardText.WaitingForYou, shell.Chip.Text);
        Assert.Equal(1, shell.NeedsYou.Count);
        Assert.StartsWith("Run a command?", shell.NeedsYou.Text, StringComparison.Ordinal);
        Assert.Equal(RunText.WaitingForCommand, shell.Board.Lane.Display.Running);
        Assert.Single(shell.Runs.Session!.PendingApprovals); // it waits: nothing answered it by itself

        Assert.False(shell.RequestWindowClose());
        _ui.Drain();
        Assert.True(shell.CloseRunning.RefusesApproval); // the close says on the main path that the command will be refused
        shell.CloseRunning.KeepWorkingCommand.Execute(null);
        var pending = shell.Runs.Session.PendingApprovals.Single();
        shell.Runs.Session.Resolve(pending, Core.Permissions.ApprovalDecision.Deny);
        await Settle(() => Ended(shell, "021"), "021 delivered once answered");
    }

    /// <summary>A first run of <paramref name="spec"/> held at its first model call, then closed: the feature is in progress.</summary>
    private async Task LeaveInProgress(string spec)
    {
        _box.Approve(spec);
        _box.Gate.Arm();
        var ui = new QueuedDispatcher();
        await using var first = _box.Session(ui);
        Assert.True(first.Start(spec).IsSuccess);
        await _box.Gate.Entered;
        await first.CloseAsync();
        Assert.False(_box.AnyLockLive());
    }

    /// <summary>The spec's run lock taken in the name of another live process, as the command line's <c>deliver</c> holds it.</summary>
    private static readonly SystemProcessProbe Real = new();

    private RunLock HoldAsAnotherProcess(string spec)
    {
        var other = Process.GetProcesses().Select(p => p.Id).Where(id => id != Environment.ProcessId)
            .First(id => Real.StartTimeOf(id) is not null);
        Assert.True(RunLock.Acquire(_box.Paths.LockFile(spec), new OtherProcess(other)).TryGetValue(out var held));
        return held;
    }

    private sealed class OtherProcess(int pid) : IProcessProbe
    {
        public int CurrentPid => pid;

        public DateTimeOffset? StartTimeOf(int id) => Real.StartTimeOf(id);
    }

    /// <summary>Approves with the real Hosting service (no model involved); the plan itself is the fixture's.</summary>
    private sealed class ApprovingPlanner(SessionSandbox box) : IPlanner
    {
        public List<string> Approved { get; } = [];

        public Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct) =>
            Task.FromResult(new PlanCallResult(PlannerEnd.Planned, "planned", null));

        public Task<ApproveOutcome> ApproveAsync(string root, string specId)
        {
            Approved.Add(specId);
            box.Approve(specId);
            return Task.FromResult(new ApproveOutcome(null));
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Stops a live run and waits for it without blocking a pool thread (classes run in parallel); xUnit then calls Dispose.</summary>
    public async Task DisposeAsync()
    {
        if (_shell is { } shell)
        {
            _ = shell.Runs.Session?.CloseAsync();
            if (shell.Runs.Session?.Completion is { } completion)
                await completion.WaitAsync(TimeSpan.FromSeconds(30));
            shell.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var feed in _feeds)
            feed.Dispose();
        _ui.Dispose();
        _box.Dispose();
        TempTree.Delete(_data);
    }
}
