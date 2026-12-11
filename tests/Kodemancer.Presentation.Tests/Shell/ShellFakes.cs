using Kodemancer.Core.Models;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Watch;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>Runs posted work at once, on the caller's thread (the tests have no UI thread).</summary>
internal sealed class InlineDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

internal sealed class FakePicker : IFolderPicker
{
    public string? Next { get; set; }

    public int Opened { get; private set; }

    public Task<string?> PickFolderAsync()
    {
        Opened++;
        return Task.FromResult(Next);
    }
}

internal sealed class FakeClipboard : IClipboard
{
    public List<string> Texts { get; } = [];

    public void SetText(string text) => Texts.Add(text);
}

internal sealed class FakeLauncher : ILauncher
{
    public List<string> Opened { get; } = [];

    public void OpenFolder(string path) => Opened.Add(path);

    /// <summary>M3-10: files opened in their editor ("Change the task").</summary>
    public List<string> Files { get; } = [];

    public void OpenFile(string path) => Files.Add(path);
}

internal sealed class FakeConnections(int count = 0) : IModelConnections
{
    public int Value { get; set; } = count;

    public int Count() => Value;
}

/// <summary>Records every program run and answers from a script (exit code and output per argument list).</summary>
internal sealed class RecordingRunner : IProcessRunner
{
    private readonly List<(string Program, string Args, string Folder)> _runs = [];

    /// <summary>What ran so far, a snapshot: the background hand-off calls the runner too (M3-38).</summary>
    public IReadOnlyList<(string Program, string Args, string Folder)> Runs
    {
        get
        {
            lock (_runs)
                return [.. _runs];
        }
    }

    public void Clear()
    {
        lock (_runs)
            _runs.Clear();
    }

    public Func<IReadOnlyList<string>, ProcessOutcome?> Answer { get; set; } = args =>
        args[0] == "config" ? new ProcessOutcome(0, "someone\n") : new ProcessOutcome(0, string.Empty);

    /// <summary>Makes <c>init</c> and the empty commit real (LibGit2Sharp), so the folder then opens as a project.</summary>
    public bool Effective { get; set; }

    public Task<ProcessOutcome?> RunAsync(string program, IReadOnlyList<string> args, string workingDirectory, CancellationToken ct)
    {
        lock (_runs)
            _runs.Add((program, string.Join(' ', args), workingDirectory));
        var answer = Answer(args);
        if (Effective && answer is { ExitCode: 0 })
        {
            if (args[0] == "init")
                LibGit2Sharp.Repository.Init(workingDirectory);
            if (args[0] == "commit")
            {
                using var repo = new LibGit2Sharp.Repository(workingDirectory);
                var sig = new LibGit2Sharp.Signature("Test", "test@example.invalid", DateTimeOffset.UnixEpoch);
                repo.Commit("Initial commit", sig, sig, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
            }
        }
        return Task.FromResult(answer);
    }
}

/// <summary>A watch that fires only when a test calls <see cref="Raise"/> (a file a CLI <c>deliver</c> would write).</summary>
internal sealed class ManualWatch : IFileWatch
{
    private readonly List<Action<FileChange>> _listeners = [];

    public Result<IDisposable, PresentationError> Watch(string folder, Action<FileChange> changed)
    {
        _listeners.Add(changed);
        return Result.Ok<IDisposable, PresentationError>(new Stop(() => _listeners.Remove(changed)));
    }

    public void Raise(string path)
    {
        foreach (var listener in _listeners.ToList())
            listener(new FileChange(path));
    }

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}

/// <summary>The shell's services with fakes, a temporary data folder and a manual clock at the frames' 14:05.</summary>
internal sealed class ShellHarness : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    public ShellHarness(int connections = 0)
    {
        DataDir = Directory.CreateTempSubdirectory("km-shell-").FullName;
        Connections = new FakeConnections(connections);
        Services = new ShellServices(new InlineDispatcher(), Picker, Clipboard, Launcher, Connections, Runner, Time, DataDir, Feed)
        {
            SpendFeeds = (root, time) => new LiveSpendFeed(root, Watch, time) { Background = work => work() }, // M3-09: the manual watch, never the file system's; reads inline (LiveCostTests has the thread-pool case)
        };
    }

    public string DataDir { get; }

    public ManualTimeProvider Time { get; } = new(Now);

    public FakePicker Picker { get; } = new();

    public FakeClipboard Clipboard { get; } = new();

    public FakeLauncher Launcher { get; } = new();

    public FakeConnections Connections { get; }

    public RecordingRunner Runner { get; } = new();

    public ShellServices Services { get; }

    public List<BoardFeed> Feeds { get; } = [];

    public ManualWatch Watch { get; } = new();

    /// <summary>The real reader with the fixtures' process probe (PID 4242 alive) and the manual watch, never the file system watcher.</summary>
    private BoardFeed Feed(string root, SnapshotOptions options)
    {
        var probe = AppFixtures.Options(options.CapUsd);
        var feed = new BoardFeed(root, () => ProjectSnapshotReader.Read(root, probe), Watch, Time);
        Feeds.Add(feed);
        return feed;
    }

    public ShellViewModel Shell(LaunchOptions? options = null, AppPreferences? preferences = null, ShellServices? services = null) =>
        new(services ?? Services, options ?? LaunchOptions.Default, preferences ?? new AppPreferences());

    public void Dispose()
    {
        foreach (var feed in Feeds)
            feed.Dispose();
        TempTree.Delete(DataDir); // may hold a Git repository (read-only objects on Windows)
    }
}
