using Kodemancer.Core.Binding;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Watch;

namespace Kodemancer.Presentation.Shell;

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
