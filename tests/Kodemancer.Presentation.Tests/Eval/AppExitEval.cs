using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Repos;
using LibGit2Sharp;

namespace Kodemancer.Presentation.Tests.Eval;

/// <summary>
/// M3-18: the world of the app exit eval. The M3-07 session repository (drafts 021 and 022) with its home, data and config
/// folders in TMPDIR; the real Hosting composition behind the shell's <see cref="ProjectSession"/>, the real planner
/// (<see cref="HostedPlanner"/>), the real <c>setup-done</c>; every model is <see cref="AppEvalScript"/> and every command
/// "passes" without running (<see cref="SessionSandbox"/>). The shell is driven as the window drives it: its commands, its
/// panels, its pages, on a queued "UI thread". No real key, no network, no user folder.
/// </summary>
internal sealed class AppExitEval : IAsyncDisposable
{
    /// <summary>The second feature: a fixture draft, approved from Conversation while the first one builds.</summary>
    public const string Second = "022";

    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();
    private readonly ManualWatch _watch = new();
    private readonly string _data = Directory.CreateTempSubdirectory("km-app-eval-").FullName;
    private readonly List<BoardFeed> _feeds = [];
    private int _disposed;

    public AppExitEval()
    {
        Script = new AppEvalScript(IdeaService.NextId(_box.Paths), () => File.Exists(InstalledMarker));
        _box.Override = Script.Answer;
    }

    public AppEvalScript Script { get; }

    /// <summary>The feature planned in the eval (the New feature flyout's id).</summary>
    public string First => Script.SpecId;

    public string Root => _box.Root;

    public DeliveryPaths Paths => _box.Paths;

    public QueuedDispatcher Ui => _ui;

    /// <summary>The window's view model; replaced when the app is "killed" and opened again.</summary>
    public ShellViewModel Shell { get; private set; } = null!;

    /// <summary>Called at every crash point of the runner, reconcile and integration; throwing simulates a kill (M2-14).</summary>
    public Action<string>? CrashPoint
    {
        get => _box.CrashPoint;
        set => _box.CrashPoint = value;
    }

    /// <summary>What the person did on the computer for T3's host setup: the tool is there once this file is.</summary>
    private string InstalledMarker => Path.Combine(_data, "notes-tool.installed");

    public void Install() => File.WriteAllText(InstalledMarker, "installed\n");

    /// <summary>A new window on the same data folder (recent projects, preferences), the project not yet opened.</summary>
    public ShellViewModel NewShell()
    {
        var host = _box.Host();
        var catalog = new AppCatalog(new CatalogService(null, () => new SettingsServices.RefusingHandler()));
        var services = new ShellServices(_ui, new FakePicker(), new FakeClipboard(), new FakeLauncher(), new FakeConnections(1),
            new RecordingRunner(), TimeProvider.System, _data, Feed)
        {
            SpendFeeds = (root, time) => new LiveSpendFeed(root, _watch, time) { Background = work => work() },
            Runs = host,
            Planner = new HostedPlanner(host, _box.ConfigPath, ProjectSessionOptions.DefaultCatalog),
            Settings = new SettingsServices(host, catalog,
                (c, m, _, _) => Task.FromResult(new Hosting.KeyTestResult(c.Id, m, Hosting.KeyTestStatus.Failed, "not_configured")), _box.ConfigPath),
            // Setup done and a decision panel's answer run Hosting's services on the sandbox's host, never the system's.
            CheckSetup = async (root, spec, task, ct) =>
            {
                var done = await SetupDoneService.ResumeAsync(_box.Host(), root, spec, task, ct).ConfigureAwait(false);
                return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
            },
            AnswerWait = (root, spec, task, option, note, shown) =>
            {
                var done = DeliveryService.Unblock(_box.Host(), root, new DeliverySettings(spec), task, option, note, shown);
                return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
            },
            // Nothing in the scenario raises a limit, accepts a review or checks a hand-off: these would run on the system's host.
            ContinueWait = (_, _, _, _) => throw new InvalidOperationException("the eval raises no limit"),
            ReviewAnswer = (_, _, _, _, _) => throw new InvalidOperationException("the eval answers no review"),
            CheckHandoff = (_, _) => throw new InvalidOperationException("the eval checks no hand-off"),
        };
        Shell = new ShellViewModel(services, LaunchOptions.Default, new AppPreferences());
        return Shell;
    }

    private BoardFeed Feed(string root, SnapshotOptions options)
    {
        var feed = new BoardFeed(root, () => ProjectSnapshotReader.Read(root, options), _watch, TimeProvider.System, TimeSpan.FromMilliseconds(20));
        lock (_feeds)
            _feeds.Add(feed);
        return feed;
    }

    /// <summary>
    /// The longest any one step may take. The queued dispatcher fails only when nothing is posted for a while, and a waiting
    /// panel's clock posts every second, so a step that never comes would otherwise wait for ever.
    /// </summary>
    public static readonly TimeSpan StepLimit = TimeSpan.FromMinutes(3);

    public Task Settle(Func<bool> done, string what) => Settle(done, () => "", what);

    /// <summary>Settles until <paramref name="done"/>; a hang fails with what was last seen.</summary>
    public async Task Settle(Func<bool> done, Func<string> seen, string what)
    {
        var until = DateTime.UtcNow + StepLimit;
        try
        {
            await _ui.DrainUntil(() => done() || DateTime.UtcNow > until, what);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(ex.Message + "; last seen: " + seen(), ex);
        }
        if (!done())
            throw new TimeoutException($"waited {StepLimit.TotalMinutes} min for {what}; last seen: {seen()}");
    }

    /// <summary>Drains until a command's task ends (its result included); a hang fails after <see cref="StepLimit"/>.</summary>
    public async Task Await(Task task, string what)
    {
        var draining = _ui.DrainUntil(task, what);
        if (await Task.WhenAny(draining, Task.Delay(StepLimit)) != draining)
            throw new TimeoutException($"waited {StepLimit.TotalMinutes} min for {what}");
        await draining;
        await task;
    }

    /// <summary>What the app's file watch reports when a file of the project changed outside the run (here: the manual watch).</summary>
    public void Changed(string path) => _watch.Raise(path);

    public SpecState? State(string spec) =>
        File.Exists(Paths.StateFile(spec)) && new StateStore(Paths).Load(spec) is { IsSuccess: true } loaded ? loaded.Value.State : null;

    public bool Completed(string spec) => State(spec)?.Status == SpecStatus.Completed;

    /// <summary>The sum of the feature's <c>spend.jsonl</c> (planner, executors, reviewers), read straight from the file.</summary>
    public decimal SpendInFile(string spec) => SpendLog.Read(Paths.SpendFile(spec)).Value.Spec.Usd;

    /// <summary>
    /// The Board as two equal runs draw it, minus what differs between them (spend, tokens, commits, times): the lane, the
    /// queue, Needs you, the last delivered feature; each feature's state per task (status and rejections); and the files of
    /// each feature's integration branch outside its receipts.
    /// </summary>
    public SortedDictionary<string, string> BoardSnapshot()
    {
        var board = Shell.Project?.Snapshot ?? throw new InvalidOperationException("the Board is not read");
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["board/active"] = board.Active?.SpecId ?? "none",
            ["board/queue"] = string.Join(", ", board.Queue.Select(q => $"{q.Position}:{q.SpecId}:{q.Status}:{q.TaskCount}")),
            ["board/needs-you"] = string.Join(", ", board.NeedsYou.Select(n => $"{n.SpecId}/{n.TaskId}/{n.Kind}/{n.Code}")),
            ["board/parked"] = string.Join(", ", board.Parked.Select(p => p.Lane.SpecId)),
            ["board/last-delivered"] = board.LastDelivered is { } last ? $"{last.SpecId}:{last.Title}:{last.Tasks}" : "none",
            ["board/continue"] = Shell.Board.ShowContinue.ToString(),
        };
        foreach (var spec in new[] { First, Second })
        {
            var state = State(spec);
            result[$"state/{spec}"] = state?.Status.ToString() ?? "missing";
            foreach (var task in state?.Tasks ?? [])
                result[$"state/{spec}/{task.TaskId}"] = $"{task.Status} rejections={task.Findings.Count} waits={string.Join('+', task.NeedsYou.Select(n => n.Kind).Distinct())}";
            using var repo = new Repository(Root);
            if (repo.Branches["kodemancer/" + spec]?.Tip is not { } tip)
                continue;
            foreach (var (path, text) in Files(tip.Tree, ""))
                result[$"git/{spec}/{path}"] = path.Contains("/receipts/", StringComparison.Ordinal) ? "receipt" : text;
        }
        return result;
    }

    private static IEnumerable<(string Path, string Text)> Files(Tree tree, string prefix)
    {
        foreach (var entry in tree)
        {
            var path = prefix + entry.Name;
            if (entry.Target is Tree sub)
            {
                foreach (var file in Files(sub, path + "/"))
                    yield return file;
            }
            else if (entry.Target is Blob blob)
            {
                yield return (path, blob.GetContentText().ReplaceLineEndings("\n"));
            }
        }
    }

    /// <summary>Stops a live run and waits for it without blocking a pool thread, then removes every folder the eval made.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        await CloseShellAsync();
        lock (_feeds)
        {
            foreach (var feed in _feeds)
                feed.Dispose();
        }
        _ui.Dispose();
        _box.Dispose();
        TempTree.Delete(_data);
    }

    /// <summary>The window goes away: a live run is stopped at its safe point first (a killed run has none left).</summary>
    public async Task CloseShellAsync()
    {
        if (Shell is not { } shell)
            return;
        _ = shell.Runs.Session?.CloseAsync();
        if (shell.Runs.Session?.Completion is { } completion)
            await completion.WaitAsync(TimeSpan.FromSeconds(60));
        shell.Dispose();
        _ui.Drain();
    }
}
