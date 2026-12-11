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
/// M3-10: the world of the UI scenes "a command waits under the lane" (<c>--runs ask</c> and <c>ask-composite</c>), proven here
/// because the scenes run on Windows CI only: the mockups' project with 015 planned, Approve plan, the simulated model asking
/// for one command, the real broker in the hosted run. Answering in the panel resolves the waiting command in that run. Nothing
/// calls a model, runs a command, reads a real key or writes outside the temp folders.
/// </summary>
public sealed class NeedsYouSceneTests : IAsyncLifetime, IDisposable
{
    private readonly QueuedDispatcher _ui = new();
    private readonly ManualWatch _watch = new();

    /// <summary>
    /// The shell's clock (M3-23 review round 3, Windows CI): the answered panel keeps its place for
    /// <see cref="NeedsYouViewModel.ResolvedLinger"/>; on the real clock a slow runner passed it before the assertions read the
    /// panel. The board feed's debounce keeps the real clock.
    /// </summary>
    private readonly Kodemancer.Testing.Fakes.ManualTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private readonly string _outside = Directory.CreateTempSubdirectory("km-scene-needs-").FullName;
    private readonly List<BoardFeed> _feeds = [];
    private readonly FixtureRepo _repo = SceneProject();
    private ShellViewModel? _shell;

    /// <summary>The scene's arrangement (as the approve-to-building scene): 015 planned, 011's approval removed, nothing in line.</summary>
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

    private ShellViewModel Shell(string word)
    {
        var config = Hosting.HostPaths.DefaultConfigFile(new Hosting.HostContext { GetEnv = Env })!;
        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        File.WriteAllText(config, SceneRuns.Config);
        var host = SimulatedRuns.Host(Env, Data, word);
        var catalog = new AppCatalog(new CatalogService(Path.Combine(Data, "catalog"), () => new SettingsServices.RefusingHandler()));
        var services = new ShellServices(_ui, new FakePicker(), new FakeClipboard(), new FakeLauncher(), new FakeConnections(1),
            new RecordingRunner(), _time, Data, Feed)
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

    private async Task<ShellViewModel> Waiting(string word)
    {
        var shell = Shell(word);
        await shell.OpenPathAsync(_repo.Root);
        await _ui.DrainUntil(() => shell.Project?.Snapshot is not null, "the project read");
        var opened = shell.Conversation.OpenAsync(_repo.Root, "015");
        await _ui.DrainUntil(opened, "the plan opened");
        await opened;
        var approving = shell.Conversation.ApproveCommand.ExecuteAsync(null);
        await _ui.DrainUntil(approving, "the plan approved");
        await approving;
        try
        {
            await _ui.DrainUntil(() => shell.RunWord == "waiting" && shell.Waits.Lane.Approval is not null, "the command waits under the lane");
        }
        catch (TimeoutException)
        {
            var st = shell.Runs.Session?.Status;
            throw new Xunit.Sdk.XunitException($"word={shell.RunWord} phase={st?.Phase} err={st?.Error} report={st?.LastReport?.Code}/{st?.LastReport?.Detail} approvals={shell.Runs.Approvals.Count}");
        }
        return shell;
    }

    [Fact]
    public async Task Scene_Ask_TheCommandWaitsUnderTheLane_AllowResumesTheHostedRun()
    {
        var shell = await Waiting(SimulatedRuns.Ask);

        var panel = shell.Waits.Lane.Approval!;
        Assert.Equal((SimulatedRuns.AskedCommand, NeedsYouText.RunCommand, false), (panel.Command, panel.Title, panel.AlwaysEnabled));
        Assert.Equal(1, shell.NeedsYou.Count);
        Assert.Contains(NeedsYouList.Count(1), shell.Board.Subtitle, StringComparison.Ordinal); // the live approval is counted in the header
        Assert.Equal(NeedsYouText.NavCommand + " · Monthly statement for each customer", Assert.Single(shell.Waits.NavLines).Text);
        Assert.True(Assert.Single(shell.Waits.Rows).PausedHere);
        shell.GoToNeedsYouCommand.Execute(null);
        Assert.Equal("needs-you:command", shell.SceneState);

        var allowing = panel.AllowCommand.ExecuteAsync(null);
        await _ui.DrainUntil(allowing, "the broker answered");
        await allowing;
        _ui.Drain(); // review F-01: the resolution's event, posted while Resolve ran, has reached the list

        // The outcome is on screen in both places: the panel kept its place under the lane and on the page (Confirm).
        Assert.Same(panel, shell.Waits.Lane.Approval);
        Assert.Same(panel, shell.Waits.Page.Approval);
        Assert.Equal(NeedsYouText.AllowedOnce, shell.Waits.Lane.Approval!.Outcome);
        Assert.Equal("needs-you:command", shell.SceneState);
        await _ui.DrainUntil(() => shell.RunWord == "building" && shell.Runs.Approvals.Count == 0, "the run goes on");
        Assert.Empty(shell.Runs.Session!.PendingApprovals);
    }

    [Fact]
    public async Task Scene_AskComposite_ListsTheParts_DenyResumesTheHostedRun()
    {
        var shell = await Waiting(SimulatedRuns.AskComposite);

        var panel = shell.Waits.Lane.Approval!;
        Assert.Equal(SimulatedRuns.AskedComposite, panel.Command);
        Assert.Equal(["npx tsx scripts/reset-test-db.ts", "node scripts/seed-invoices.mjs --count 80000"], panel.Parts.Select(p => p.Command));
        Assert.False(panel.AlwaysEnabled);

        var denying = panel.DontAllowCommand.ExecuteAsync(null);
        await _ui.DrainUntil(denying, "the broker answered");
        await denying;
        _ui.Drain();

        Assert.Same(panel, shell.Waits.Lane.Approval);
        Assert.Equal(NeedsYouText.NotAllowed, shell.Waits.Lane.Approval!.Outcome);
        await _ui.DrainUntil(() => shell.RunWord == "building" && shell.Runs.Approvals.Count == 0, "the run goes on without it");
    }

    public Task InitializeAsync() => Task.CompletedTask;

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
