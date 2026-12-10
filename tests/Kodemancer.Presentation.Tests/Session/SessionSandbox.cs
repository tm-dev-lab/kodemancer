using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// M3-07: one checked-out repository from <c>tests/fixtures/app/session</c> (specs 021 and 022, one file per task) with a
/// home, local data and config folder beside it; every model is the keyed fake of the exit eval (<see cref="DeliveryScript"/>)
/// behind a <see cref="ModelGate"/>, every proof command passes without running. No real key, no network.
/// </summary>
internal sealed class SessionSandbox : IDisposable
{
    private readonly string _outside = Directory.CreateTempSubdirectory("km-session-").FullName;

    public SessionSandbox()
    {
        Repo = FixtureRepo.BuildCheckedOut(FixtureRepo.SourcePath("tests/fixtures/app/session"));
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, Config);
    }

    public FixtureRepo Repo { get; }

    public string Root => Repo.Root;

    public DeliveryPaths Paths => new(Root);

    public string ConfigPath => Path.Combine(_outside, "config", "config.json");

    public ModelGate Gate { get; } = new();

    /// <summary>Called at every crash point of the runner, reconcile and integration; throwing simulates a kill (M2-14).</summary>
    public Action<string>? CrashPoint { get; set; }

    /// <summary>Answers an executor or reviewer request first; null falls through to <see cref="DeliveryScript"/>.</summary>
    public Func<ModelRequest, ScriptedTurn?>? Override { get; set; }

    private static readonly DeliveryScript Script = new("", "");

    public HostContext Host() => new()
    {
        GetEnv = Env,
        IsWindows = OperatingSystem.IsWindows(),
        Credentials = new AnyKey(),
        BackendOverride = _ => new GatedBackend(new FakeModelBackend((request, _) => Override?.Invoke(request) ?? Script.Answer(request)), Gate),
        LocalDataRoot = Path.Combine(_outside, "localdata"),
        CurrentDirectory = Root,
        CommandRunner = () => new PassingRunner(),
        CrashPoint = point => CrashPoint?.Invoke(point),
    };

    private string? Env(string name) => name switch
    {
        "HOME" or "USERPROFILE" => Path.Combine(_outside, "home"),
        "APPDATA" or "XDG_CONFIG_HOME" => Path.Combine(_outside, "appdata"),
        "LOCALAPPDATA" or "XDG_DATA_HOME" => Path.Combine(_outside, "localappdata"),
        "PATH" => Environment.GetEnvironmentVariable("PATH"),
        _ => null,
    };

    /// <summary>Approves a fixture spec with the real Hosting service (branch, hashes, ignore file).</summary>
    public void Approve(string spec)
    {
        var approved = ApprovalService.Approve(Host(), Root, spec);
        Assert.True(approved.Error is null, approved.Error?.Message);
    }

    public ProjectSession Session(IUiDispatcher dispatcher, Func<string, DeliverySettings>? settings = null) => new(Root, new ProjectSessionOptions
    {
        Host = Host(),
        Dispatcher = dispatcher,
        ConfigPath = ConfigPath,
        Settings = settings ?? (spec => new DeliverySettings(spec)),
    });

    /// <summary>What the command line's <c>deliver</c> runs: the same Hosting service, in this process (the lock is per process and file).</summary>
    public async Task<RunReport> CliDeliver(string spec)
    {
        var prepared = DeliveryService.Prepare(Host(), Root, new DeliverySettings(spec), ConfigPath, ProjectSessionOptions.DefaultCatalog);
        Assert.True(prepared.IsSuccess, prepared.IsSuccess ? null : prepared.Error.Message);
        using var delivery = prepared.Value;
        return await delivery.RunAsync(CancellationToken.None);
    }

    public SpecState State(string spec) => new StateStore(Paths).Load(spec).Value.State!;

    /// <summary>
    /// The session's one problem log, read while the session may still hold it open for writing (shared read and write,
    /// as Windows refuses a plain read of a file another handle writes).
    /// </summary>
    public string SessionLogText()
    {
        var file = Assert.Single(Directory.GetFiles(Path.Combine(Paths.Root, "logs", "app", "session"), "*.jsonl"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Whether any delivery lock (a spec's or the project's) is held by a live process.</summary>
    public bool AnyLockLive()
    {
        var probe = new SystemProcessProbe();
        return Directory.Exists(Paths.StateDir) && Directory.EnumerateFiles(Paths.StateDir).Where(f => f.EndsWith("lock", StringComparison.Ordinal))
            .Any(f => RunLock.IsLive(f, probe));
    }

    public static ScriptedTurn Call(string tool, object args) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, tool, JsonSerializer.Serialize(args))]);

    private const string Config = """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic", "lab": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "lab": "openai" }
          ],
          "tiers": {
            "deep": { "connection": "claude", "model": "claude-opus-4-1" },
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    public void Dispose()
    {
        Repo.Dispose();
        foreach (var f in Directory.EnumerateFiles(_outside, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_outside, recursive: true);
    }

    /// <summary>Every target holds a fake key built at runtime (the backend is replaced anyway).</summary>
    private sealed class AnyKey : ICredentialStore
    {
        public string? Read(string target) => "sk-" + "test-" + new string('x', 16);

        public void Write(string target, string secret)
        {
        }

        public bool Delete(string target) => false;
    }

    /// <summary>Every proof command "passes" with a line of output (a silent pass is refused as an empty proof).</summary>
    private sealed class PassingRunner : ICommandRunner
    {
        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct) => Task.FromResult(new CommandResult
        {
            Termination = CommandTermination.Exited, ExitCode = 0, Stdout = "ok\n", StdoutBytes = 3,
            Duration = TimeSpan.FromMilliseconds(1), Timeout = spec.Timeout, Limits = spec.Limits,
        });
    }
}

/// <summary>
/// Holds the next model call once armed: <see cref="Entered"/> completes when a call reaches it, and the call waits for
/// <see cref="Open"/> or its cancellation (the session's close). Deterministic: no clock, no sleep.
/// </summary>
internal sealed class ModelGate
{
    private TaskCompletionSource _entered = New();
    private TaskCompletionSource _release = New();
    private int _armed;

    public Task Entered => _entered.Task;

    public void Arm()
    {
        _entered = New();
        _release = New();
        Volatile.Write(ref _armed, 1);
    }

    public void Open() => _release.TrySetResult();

    public async Task PassAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 0)
            return;
        var release = _release.Task;
        _entered.TrySetResult();
        await release.WaitAsync(ct);
    }

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class GatedBackend(IModelBackend inner, ModelGate gate) : IModelBackend
{
    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        await gate.PassAsync(cancellationToken);
        return await inner.CompleteAsync(request, cancellationToken);
    }
}
