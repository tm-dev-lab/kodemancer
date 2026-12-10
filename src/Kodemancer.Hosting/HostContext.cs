using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Windows;

namespace Kodemancer.Hosting;

/// <summary>
/// M3-02: what the shared services take from the process, injectable and console-free: environment, OS, the
/// credential store and the test seams. The CLI builds one from its own host; the app uses <see cref="System"/>.
/// </summary>
public sealed class HostContext
{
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

    public string CurrentDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>M3-27: the folder of the catalog's local copy (tests: a temp folder); null uses <see cref="HostPaths.DataDirectory"/>.</summary>
    public string? CatalogFolder { get; init; }

    /// <summary>M3-27: the HTTP handler of the catalog fetch (tests: a fake; no real network); null uses the system's (proxy settings included).</summary>
    public Func<HttpMessageHandler>? CatalogHandler { get; init; }

    /// <summary>M3-27: the clock that ages the catalog's local copy (tests: a manual clock).</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary><c>setup-done</c>: the host's persistent environment (tests: a fake registry).</summary>
    public IHostEnvironmentSource HostEnvironment { get; init; } = new RegistryEnvironment();

    /// <summary><c>setup-done</c> and proof: runs the commands (tests: a fake runner).</summary>
    public Func<ICommandRunner> CommandRunner { get; init; } = CommandRunners.ForCurrentOs;

    /// <summary>The real process: its environment, and Credential Manager on Windows only (M1-19).</summary>
    public static HostContext System() => new()
    {
        GetEnv = Environment.GetEnvironmentVariable,
        Credentials = OperatingSystem.IsWindows() ? new WindowsCredentialStore() : null,
    };
}

/// <summary>The backend services real models are built with.</summary>
public static class Backends
{
    /// <summary>The HTTP client of real backends: no redirects (PRV common layer).</summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    public static BackendServices Services(Action<TransportNotice>? onNotice) =>
        new(CreateHttpClient()) { OnNotice = onNotice };
}
