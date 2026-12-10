using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Testing.Evals;

namespace Kodemancer.Cli;

/// <summary>
/// Everything the CLI takes from the process, injectable: output streams, input, environment, OS, the credential
/// reader, and (tests only) a backend that replaces the resolved one.
/// </summary>
public sealed class CliHost
{
    public required TextWriter Out { get; init; }

    public required TextWriter Err { get; init; }

    public required IConsoleInput Input { get; init; }

    public required Func<string, string?> GetEnv { get; init; }

    public bool IsWindows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>Windows Credential Manager (M1-19: the only key store). Null off Windows: key commands and key resolution are unsupported.</summary>
    public ICredentialStore? Credentials { get; init; }

    /// <summary>Replaces the resolved backend (tests: the fake provider; no network, no real key).</summary>
    public Func<ResolvedModel, IModelBackend>? BackendOverride { get; init; }

    /// <summary>Tests only (M2-14): called at each named crash point of the runner, reconcile and integration; throwing simulates a kill.</summary>
    public Action<string>? CrashPoint { get; init; }

    /// <summary>Tests only (M2-14): the local data folder that holds the task worktrees; null uses the user's.</summary>
    public string? LocalDataRoot { get; init; }

    /// <summary>
    /// Optional limit on an approval prompt, then Deny (LTP-076). Null, the default, waits for the answer
    /// (market audit Q3); Ctrl+C still denies.
    /// </summary>
    public TimeSpan? ApprovalTimeout { get; init; }

    public string CurrentDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>Resolves the tools eval scenarios declare (tests: a fake probe runner).</summary>
    public Func<ToolResolver> Tools { get; init; } = () => ToolResolver.System;

    /// <summary><c>setup-done</c>: the host's persistent environment (tests: a fake registry).</summary>
    public Kodemancer.Core.Delivery.Runner.IHostEnvironmentSource HostEnvironment { get; init; } = new Kodemancer.Core.Tools.Commands.Windows.RegistryEnvironment();

    /// <summary><c>setup-done</c>: runs the verify command (tests: a fake runner).</summary>
    public Func<Kodemancer.Core.Tools.Commands.ICommandRunner> CommandRunner { get; init; } = Kodemancer.Core.Tools.Commands.CommandRunners.ForCurrentOs;

    /// <summary>M3-27: the catalog's local copy folder (tests: a temp folder); null uses the per-user data folder.</summary>
    public string? CatalogFolder { get; init; }

    /// <summary>M3-27: the catalog fetch's HTTP handler (tests: a fake, never the network); null uses the system's.</summary>
    public Func<HttpMessageHandler>? CatalogHandler { get; init; }

    /// <summary>M3-27: the clock that ages the catalog (tests: a manual clock).</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public static CliHost System() => new()
    {
        Out = Console.Out,
        Err = Console.Error,
        Input = new SystemConsoleInput(),
        GetEnv = Environment.GetEnvironmentVariable,
        Credentials = OperatingSystem.IsWindows() ? new WindowsCredentialStore() : null,
    };

    private HostContext? _context;

    /// <summary>M3-02: the console-free part of this host, for the shared services in <c>Kodemancer.Hosting</c>.</summary>
    public HostContext Context => _context ??= new HostContext
    {
        GetEnv = GetEnv,
        IsWindows = IsWindows,
        Credentials = Credentials,
        BackendOverride = BackendOverride,
        CrashPoint = CrashPoint,
        LocalDataRoot = LocalDataRoot,
        CurrentDirectory = CurrentDirectory,
        HostEnvironment = HostEnvironment,
        CommandRunner = CommandRunner,
        CatalogFolder = CatalogFolder,
        CatalogHandler = CatalogHandler,
        Time = Time,
    };
}
