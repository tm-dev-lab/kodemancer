using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Hosting;

namespace Kodemancer.Presentation.Session;

/// <summary>
/// M3-28: the simulated model of the UI scenes (launch option <c>--runs hold</c>). Every model call holds until the run is
/// cancelled (Pause, close), so a scene settles on "Building" and never reaches a provider: no key is read from Windows
/// Credential Manager (an in-memory placeholder is handed to the binder, which the held backend never sends), no network,
/// no proof command (the executor never finishes a turn).
/// </summary>
public static class SimulatedRuns
{
    /// <summary>The launch words: <c>off</c> hosts no run (the file feed only, as before M3-28); <c>hold</c> the held model.</summary>
    public const string Off = "off";
    public const string Hold = "hold";

    public static bool IsKnown(string? word) => word is Off or Hold;

    /// <summary>
    /// A host for held runs: the process environment for the config file, no real key store, the held backend, and everything
    /// a run writes outside the project (task worktrees, the catalog's copy) under <paramref name="dataDir"/>, the scene's own
    /// folder, never the user's. Commands are refused without starting anything (the held executor never asks for one).
    /// </summary>
    public static HostContext Host(Func<string, string?> getEnv, string dataDir)
    {
        ArgumentNullException.ThrowIfNull(getEnv);
        ArgumentException.ThrowIfNullOrEmpty(dataDir);
        return new()
        {
            GetEnv = getEnv,
            Credentials = new PlaceholderKeys(),
            BackendOverride = _ => new HeldBackend(),
            LocalDataRoot = Path.Combine(dataDir, "simulated", "local"),
            CatalogFolder = Path.Combine(dataDir, "catalog"),
            CommandRunner = () => new NoCommands(),
        };
    }

    /// <summary>Holds every call until cancelled; it answers nothing, so nothing a model would do happens.</summary>
    public sealed class HeldBackend : IModelBackend
    {
        public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new OperationCanceledException(cancellationToken); // not reached: the delay ends only by cancellation
        }
    }

    /// <summary>Starts no process: every command ends as "could not be started".</summary>
    private sealed class NoCommands : ICommandRunner
    {
        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct) => Task.FromResult(new CommandResult
        {
            Termination = CommandTermination.StartFailed, ExitCode = null, Duration = TimeSpan.Zero, Timeout = spec.Timeout, Limits = spec.Limits,
        });
    }

    /// <summary>Every connection has a placeholder key built at run time (never stored, never sent: the backend is held).</summary>
    private sealed class PlaceholderKeys : ICredentialStore
    {
        public string? Read(string target) => "sk-" + "simulated-" + new string('0', 16);

        public void Write(string target, string secret)
        {
        }

        public bool Delete(string target) => false;
    }
}
