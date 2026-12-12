using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Watch;

namespace Kodemancer.Presentation.Shell;

/// <summary>Writes or removes the pause file; the coded failure, or null.</summary>
public delegate DeliveryError? PauseWrite(DeliveryPaths paths, bool pause, DateTimeOffset now);

/// <summary>Everything the shell's view models use from outside, so tests swap each for a fake.</summary>
public sealed record ShellServices(
    IUiDispatcher Dispatcher,
    IFolderPicker Picker,
    IClipboard Clipboard,
    ILauncher Launcher,
    IModelConnections Connections,
    IProcessRunner Processes,
    TimeProvider Time,
    string DataDir,
    Func<string, SnapshotOptions, BoardFeed> Feeds)
{
    /// <summary>M3-14: the planner behind the Conversation; none by default (planning reports that no AI service is ready).</summary>
    public IPlanner Planner { get; init; } = NoPlanner.Instance;

    /// <summary>M3-33: the fix planner of a held feature (Plan the fix); none wired: "no AI service is ready to plan".</summary>
    public Fix.IFixPlanner FixPlanner { get; init; } = Fix.NoFixPlanner.Instance;

    /// <summary>M3-24 UI part B: answers a stopped feature's spending-limit wait after its limit is raised (tests: a fake).</summary>
    public ContinueWait ContinueWait { get; init; } = RaiseLimitViewModel.Continue;

    /// <summary>M3-10: applies a waiting or stuck task's option (the CLI's <c>unblock</c>; tests: a fake).</summary>
    public AnswerWait AnswerWait { get; init; } = DecisionPanelViewModel.Unblock;

    /// <summary>M3-24 UI part B: writes (true) or removes (false) the project's pause file (tests: a failing write).</summary>
    public PauseWrite PauseWrite { get; init; } = (paths, pause, now) => pause ? ProjectPause.Pause(paths, now) : ProjectPause.Resume(paths);

    /// <summary>M3-15: Settings' key store, catalog and connection test (tests and scenes: in-memory keys, an offline catalog).</summary>
    public Settings.SettingsServices Settings { get; init; } = Kodemancer.Presentation.Settings.SettingsServices.Inert;

    /// <summary>
    /// M3-28: the host the app's runs are composed with (<see cref="ProjectSession"/>, one per open project): the process in the
    /// app, the held simulated model in the UI scenes (<see cref="SimulatedRuns"/>). Null hosts no run: the Board reads the files
    /// alone (the view-model tests and the scenes' <c>--runs off</c>). The catalog and config path are <see cref="Settings"/>'s.
    /// </summary>
    public HostContext? Runs { get; init; }

    /// <summary>
    /// M3-28: how a project's session is created (off the UI thread); the app's is <see cref="ProjectSession"/>'s constructor.
    /// Tests hold it to close the project while it is created (review F-01).
    /// </summary>
    public Func<string, ProjectSessionOptions, ProjectSession> Sessions { get; init; } = (root, options) => new ProjectSession(root, options);

    /// <summary>M3-09: the live spend feed of an open project (tests: a fake watch and the manual clock).</summary>
    public Func<string, TimeProvider, LiveSpendFeed> SpendFeeds { get; init; } = (root, time) => new LiveSpendFeed(root, new FileSystemFileWatch(), time);

    /// <summary>M3-12: Open in editor's opener (tests and scenes: one that opens nothing).</summary>
    public Review.IFileOpener FileOpener { get; init; } = Kodemancer.Presentation.Review.NoFileOpener.Instance;

    /// <summary>
    /// M3-38: the project's runs wait for a Git name and email before the hand-off (the app); off, DLV-084's fallback signs the
    /// work as before (the view-model tests' default).
    /// </summary>
    public bool AskForIdentity { get; init; }

    /// <summary>M3-13: Check again's hand-off (Hosting's, under the run lock); tests: a fake.</summary>
    public Finish.CheckHandoff CheckHandoff { get; init; } = Kodemancer.Presentation.Finish.FinishDeps.HostedCheck;

    /// <summary>M3-11: "Open administrator terminal" (the app's elevated Windows PowerShell; tests and scenes: a fake that opens nothing).</summary>
    public IAdminTerminal AdminTerminal { get; init; } = NoAdminTerminal.Instance;

    /// <summary>M3-11: Setup done (Hosting's <c>setup-done</c>; tests: a fake that runs no command).</summary>
    public CheckSetup CheckSetup { get; init; } = HostSetupChecks.SetupDone;

    /// <summary>
    /// M3-23: the project intake (the offer, the analysis, the rebuild from Git, the command list). The app's is
    /// <see cref="Intake.HostedIntake"/>; by default none is connected (the offer says an AI service is needed).
    /// </summary>
    public Intake.IIntake Intake { get; init; } = new Intake.ScriptedIntake(Kodemancer.Presentation.Intake.ScriptedIntake.None);

    /// <summary>M3-22h: the window's activity (in front, focus, popups, keys), for the report that opens by itself; tests: a fake.</summary>
    public IWindowActivity Window { get; init; } = IdleWindow.Instance;

    /// <summary>M3-22h: Windows notifications (the app's Windows App SDK one; tests and scenes: a fake that touches no OS).</summary>
    public ISystemNotices Notices { get; init; } = NoSystemNotices.Instance;

    /// <summary>The real feed: <see cref="ProjectSnapshotReader"/> and the file system, debounced (M3-04).</summary>
    public static BoardFeed RealFeed(string root, SnapshotOptions options) => BoardFeed.ForProject(root, options);
}

/// <summary>Counts the connections in the user's config file (the CLI's, M3-02); a missing or bad file counts none.</summary>
public sealed class ConfigFileConnections(HostContext host, string? explicitPath = null) : IModelConnections
{
    public int Count()
    {
        var loaded = ConfigFile.Load(host, explicitPath, repo: null);
        return loaded.TryGetValue(out var config) ? CountOf(config.Config) : 0;
    }

    private static int CountOf(ModelConfig config) => config.Connections.Count;
}
