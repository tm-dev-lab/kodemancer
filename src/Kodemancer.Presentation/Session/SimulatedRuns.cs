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

    /// <summary>
    /// M3-10: the executor asks once to run a command the allowlist does not hold, then holds (a command panel waits under the
    /// lane); <c>ask-composite</c> asks for a line of two commands joined by <c>&amp;&amp;</c> (the parts list).
    /// </summary>
    public const string Ask = "ask";
    public const string AskComposite = "ask-composite";

    /// <summary>The commands the asking scenes request: scripts, so Always is never offered (they can change into anything).</summary>
    public const string AskedCommand = "node scripts/seed-invoices.mjs --count 80000";
    public const string AskedComposite = "npx tsx scripts/reset-test-db.ts && node scripts/seed-invoices.mjs --count 80000";

    public static bool IsKnown(string? word) => word is Off or Hold or Ask or AskComposite;

    /// <summary>Every simulated word (the held model, with or without one command asked first).</summary>
    public static bool IsSimulated(string? word) => word is Hold or Ask or AskComposite;

    /// <summary>
    /// A host for held runs: the process environment for the config file, no real key store, the held backend, and everything
    /// a run writes outside the project (task worktrees, the catalog's copy) under <paramref name="dataDir"/>, the scene's own
    /// folder, never the user's. Commands are refused without starting anything (the held executor never asks for one).
    /// </summary>
    public static HostContext Host(Func<string, string?> getEnv, string dataDir, string word = Hold)
    {
        ArgumentNullException.ThrowIfNull(getEnv);
        ArgumentException.ThrowIfNullOrEmpty(dataDir);
        return new()
        {
            GetEnv = getEnv,
            Credentials = new PlaceholderKeys(),
            BackendOverride = _ => word switch
            {
                Ask => new AskingBackend(AskedCommand),
                AskComposite => new AskingBackend(AskedComposite),
                _ => new HeldBackend(),
            },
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

    /// <summary>
    /// M3-10: the first request that offers <c>run_command</c> gets one call to it (<paramref name="command"/>); every later one,
    /// and any request without the tool, holds like <see cref="HeldBackend"/>. The broker asks the human before anything runs, and
    /// an allowed command then fails to start (<see cref="NoCommands"/>): nothing runs on the machine.
    /// </summary>
    public sealed class AskingBackend(string command) : IModelBackend
    {
        private readonly HeldBackend _held = new();

        public Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            var offered = request.Tools.Any(t => t.Name == "run_command");
            var asked = request.Messages.Any(m => m.ToolCalls.Any(c => c.Name == "run_command"));
            if (!offered || asked)
                return _held.CompleteAsync(request, cancellationToken);
            var args = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command });
            var message = new ChatMessage(MessageRole.Assistant, new ContentPart[] { new ToolCallPart("simulated-call-1", "run_command", args) });
            return Task.FromResult(Result.Ok<ModelResponse, ProviderError>(new ModelResponse(message, StopReason.ToolCalls, new Usage(0, 0, 0, 0, null))));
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
