using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-28: the world of the UI scene "approve leads to building" (<c>--runs hold --planner hold</c>), proven here because the
/// scenes run on Windows CI only: the mockups' project as the scene places it (not checked out), the held model of
/// <see cref="SimulatedRuns"/>, the real approval. Nothing calls a model, reads a real key or writes outside the temp folders.
/// </summary>
public sealed class SimulatedRunSceneTests : IAsyncLifetime, IDisposable
{
    private readonly QueuedDispatcher _ui = new();
    private readonly ManualWatch _watch = new();
    private readonly string _outside = Directory.CreateTempSubdirectory("km-scene-runs-").FullName;
    private readonly List<BoardFeed> _feeds = [];
    private readonly FixtureRepo _repo = SceneProject();
    private ShellViewModel? _shell;

    /// <summary>The scene's arrangement: invoicer with the planning layer; 011's approval removed, so nothing is in line.</summary>
    private static FixtureRepo SceneProject()
    {
        var repo = FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-planning"));
        File.Delete(Path.Combine(repo.Root, ".kodemancer", "state", "011.json"));
        return repo;
    }

    private static string Layer(string name) => FixtureRepo.SourcePath("tests/fixtures/app/" + name);

    private string Data => Path.Combine(_outside, "data");

    private string? Env(string name) => name switch
    {
        "HOME" or "USERPROFILE" => Path.Combine(_outside, "home"),
        "APPDATA" or "XDG_CONFIG_HOME" => Path.Combine(_outside, "appdata"),
        "LOCALAPPDATA" or "XDG_DATA_HOME" => Path.Combine(_outside, "localappdata"),
        "PATH" => Environment.GetEnvironmentVariable("PATH"),
        _ => null,
    };

    private ShellViewModel Shell()
    {
        var config = Hosting.HostPaths.DefaultConfigFile(new Hosting.HostContext { GetEnv = Env })!;
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, SceneRuns.Config);
        var host = SimulatedRuns.Host(Env, Data);
        var catalog = new AppCatalog(new CatalogService(Path.Combine(Data, "catalog"), () => new SettingsServices.RefusingHandler()));
        var services = new ShellServices(_ui, new FakePicker(), new FakeClipboard(), new FakeLauncher(), new FakeConnections(1),
            new RecordingRunner(), TimeProvider.System, Data, Feed)
        {
            SpendFeeds = (root, time) => new LiveSpendFeed(root, _watch, time) { Background = work => work() }, // M3-09: the manual watch, not the file system's; reads inline
            Runs = host,
            Planner = new ScriptedPlanner(ScriptedPlanner.Hold, host),
            Settings = new SettingsServices(host, catalog,
                (c, m, _, _) => Task.FromResult(new Hosting.KeyTestResult(c.Id, m, Hosting.KeyTestStatus.Failed, "not_configured"))),
        };
        _shell = new ShellViewModel(services, LaunchOptions.Default with { SpendCapUsd = 15.00m }, new AppPreferences());
        return _shell;
    }

    private BoardFeed Feed(string root, SnapshotOptions options)
    {
        var feed = new BoardFeed(root, () => ProjectSnapshotReader.Read(root, options), _watch, TimeProvider.System, TimeSpan.FromMilliseconds(20));
        _feeds.Add(feed);
        return feed;
    }

    [Fact]
    public async Task Scene_ApprovePlan_BuildsTheFeatureWithTheHeldModel_CloseStopsIt()
    {
        var shell = Shell();
        await shell.OpenPathAsync(_repo.Root);
        await _ui.DrainUntil(() => shell.Runs.Session?.Status.Phase is SessionPhase.NotOpened or SessionPhase.Idle && shell.Runs.View.Activity == RunActivity.None && shell.Project?.Snapshot is not null, "the session quiet, nothing in line");
        Assert.False(shell.Board.ShowContinue); // nothing approved yet: nothing to go on
        Assert.Equal(RunActivity.None, shell.Runs.View.Activity);
        Assert.Equal("board:no-feature", shell.SceneState);

        var opened = shell.Conversation.OpenAsync(_repo.Root, "015");
        await _ui.DrainUntil(opened, "the plan opened");
        await opened;
        Assert.True(shell.Conversation.ApproveCommand.CanExecute(null), "Approve plan is off: " + shell.Conversation.ApproveReason);
        var approving = shell.Conversation.ApproveCommand.ExecuteAsync(null);
        try
        {
            await _ui.DrainUntil(approving, "the plan approved");
            await _ui.DrainUntil(() => shell.RunWord == "building", "015 building with the held model");
        }
        catch (TimeoutException)
        {
            var st = shell.Runs.Session?.Status;
            throw new Xunit.Sdk.XunitException($"approved={approving.IsCompleted} word={shell.RunWord} phase={st?.Phase} spec={st?.SpecId} err={st?.Error} report={st?.LastReport?.Code}/{st?.LastReport?.Detail} conv={shell.Conversation.State} panel={shell.Conversation.Panel?.Code}:{shell.Conversation.Panel?.Detail} page={shell.Page}");
        }
        await approving;
        await _ui.DrainUntil(() => shell.Project?.Snapshot?.Active?.SpecId == "015", "the lane drawn for 015");

        Assert.Equal("015", shell.Runs.Session!.Status.SpecId);
        Assert.Equal(ShellText.Building, shell.Chip.Text);
        Assert.Equal(ShellPage.Board, shell.Page);
        // The task worktree is in the scene's own folder (LocalDataRoot), never the user's local app data.
        // The lane reads T01 building as the attempt starts, a moment before the worktree is made: polled, bounded.
        var local = Path.Combine(Data, "simulated", "local");
        for (var i = 0; i < 300 && !(Directory.Exists(local) && Directory.EnumerateFileSystemEntries(local).Any()); i++)
            await Task.Delay(100);
        Assert.NotEmpty(Directory.EnumerateFileSystemEntries(local, "*", SearchOption.AllDirectories));

        // What the UI scene settles on, once its file watcher has seen the attempt start (raised here by hand).
        _watch.Raise(new DeliveryPaths(_repo.Root).StateFile("015"));
        for (var i = 0; i < 300 && !shell.Board.Digest.StartsWith("T01:Building,", StringComparison.Ordinal); i++)
        {
            _ui.Drain();
            await Task.Delay(100);
        }
        Assert.StartsWith("T01:Building,", shell.Board.Digest, StringComparison.Ordinal);

        // M3-22j: the hosted run's own SessionStarted reached the Board: T01's block has a live session (a step and its "for N s"),
        // with the bound model and the builder's role, not only the state's facts.
        var t01 = shell.Board.Lane.Cards.Single(c => c.Key == "T01");
        for (var i = 0; i < 300 && t01.Working?.StepFor is null; i++)
        {
            _ui.Drain();
            await Task.Delay(50);
        }
        Assert.NotNull(t01.Working?.StepFor);
        Assert.Equal(WorkingRole.Builder, t01.Working!.Role);
        Assert.NotNull(t01.Working.Model);

        var closing = shell.Runs.Session.CloseAsync();
        await _ui.DrainUntil(closing, "the held run stopped");
        Assert.False(RunLock.IsLive(new DeliveryPaths(_repo.Root).LockFile("015"), new SystemProcessProbe()));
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
        _repo.Dispose();
        TempTree.Delete(_outside);
    }
}
