using Kodemancer.Testing.Fakes;
using System.Diagnostics;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Evals;

namespace Kodemancer.Cli.Tests;

/// <summary>Scripted console input: answers in order, then end of input.</summary>
internal sealed class ScriptedInput(bool interactive, params string[] lines) : IConsoleInput
{
    private readonly Queue<string> _lines = new(lines);

    public bool IsInteractive => interactive;

    public int Reads { get; private set; }

    /// <summary>Scripted lines are typed after each prompt, so none is pending when a prompt starts.</summary>
    public void DiscardPending()
    {
    }

    public Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken ct)
    {
        Reads++;
        return Task.FromResult(_lines.TryDequeue(out var line) ? line : null);
    }

    /// <summary>Times the hidden-input path (M1-19 <c>key set</c>) was used.</summary>
    public int SecretReads { get; private set; }

    public string? ReadSecret()
    {
        SecretReads++;
        return _lines.TryDequeue(out var line) ? line : null;
    }
}

/// <summary>In-memory Windows Credential Manager (M1-19): targets to secrets.</summary>
internal sealed class FakeCredentialStore : ICredentialStore
{
    public Dictionary<string, string> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Read(string target) => Items.GetValueOrDefault(target);

    public void Write(string target, string secret) => Items[target] = secret;

    public bool Delete(string target) => Items.Remove(target);
}

/// <summary>
/// Console input backed by the production <see cref="StampedLineBuffer"/>, like stdin: lines can be typed before a
/// prompt (<see cref="Type"/>), or while the n-th prompt waits (<see cref="OnPrompt"/>, called once the read has
/// started, i.e. after the prompt is shown).
/// </summary>
internal sealed class TypedInput : IConsoleInput
{
    private readonly StampedLineBuffer _buffer = new();

    public bool IsInteractive => true;

    public int Reads { get; private set; }

    /// <summary>Called with the 1-based prompt number and a typing function while that prompt waits.</summary>
    public Action<int, Action<string>>? OnPrompt { get; init; }

    public void Type(string line) => _buffer.Add(line);

    public void DiscardPending() => _buffer.DiscardPending();

    public Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken ct)
    {
        var notBefore = Stopwatch.GetTimestamp();
        Reads++;
        OnPrompt?.Invoke(Reads, Type);
        return _buffer.ReadAfterAsync(notBefore, timeout, ct);
    }

    public string? ReadSecret() => null;
}

/// <summary>
/// A sandbox for one CLI test under TMPDIR (set per run by scripts/test.sh): a home with config and data folders
/// outside a repo folder. Deleted on dispose.
/// </summary>
internal sealed class CliSandbox : IDisposable
{
    public CliSandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "km-cli-" + Guid.NewGuid().ToString("N"));
        Home = Path.Combine(Root, "home");
        Repo = Path.Combine(Root, "repo");
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
        Env["HOME"] = Home;
    }

    public string Root { get; }

    /// <summary>
    /// M1-18c: an approved command ran. On Windows it runs through the shell helper next to the tests; elsewhere
    /// there is no helper, and the result is the coded error that comes after the gate.
    /// </summary>
    public static bool Ran(ToolResultPart result) => OperatingSystem.IsWindows()
        ? !result.IsError
        : result.Content.StartsWith("error: shell_unavailable: ", StringComparison.Ordinal);

    public string Home { get; }

    public string Repo { get; }

    public Dictionary<string, string> Env { get; } = new(StringComparer.Ordinal);

    /// <summary>The fake Credential Manager every host of this sandbox uses (M1-19).</summary>
    public FakeCredentialStore Keys { get; } = new();

    /// <summary>Stores a key under the default target of a connection, like <c>kodemancer key set</c>.</summary>
    public void SetKey(string connection, string key) => Keys.Write("Kodemancer/" + connection, key);

    /// <summary>M3-27: the catalog fetch of every host of this sandbox (offline unless a test says otherwise; never the network).</summary>
    public FakeCatalogHandler Catalog { get; } = new();

    public StringWriter Out { get; } = new();

    public StringWriter Err { get; } = new();

    /// <summary>A fake key built at runtime (never a literal secret in the source).</summary>
    public static string FakeKey { get; } = "sk-" + "ant-" + new string('x', 6) + Guid.NewGuid().ToString("N")[..12];

    public string ConfigPath => Path.Combine(Home, ".config", "kodemancer", "config.json");

    public string WriteConfig(string json, string? path = null)
    {
        path ??= ConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    public const string AnthropicConfig =
        """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1" }
          ],
          "tiers": {
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    public CliHost Host(IConsoleInput? input = null, Func<IModelBackend>? backend = null, bool windows = false,
        TimeSpan? approvalTimeout = null, ToolResolver? tools = null, bool waitForApprovals = false, bool noCredentialStore = false) => new()
    {
        Credentials = noCredentialStore ? null : Keys,
        Out = Out,
        Err = Err,
        Input = input ?? new ScriptedInput(false),
        GetEnv = name => Env.GetValueOrDefault(name),
        IsWindows = windows,
        BackendOverride = backend is null ? null : _ => backend(),
        CurrentDirectory = Root,
        ApprovalTimeout = waitForApprovals ? null : approvalTimeout ?? TimeSpan.FromSeconds(5),
        Tools = tools is null ? () => ToolResolver.System : () => tools,
        CatalogHandler = Catalog.Factory,
    };

    public void Dispose()
    {
        Out.Dispose();
        Err.Dispose();
        try
        {
            // Git objects are read-only on Windows: Directory.Delete refuses them (as in Core's GitFixture).
            if (Directory.Exists(Root))
            {
                foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(f).LinkTarget is null)
                        File.SetAttributes(f, FileAttributes.Normal);
                }
            }
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // scripts/test.sh removes the whole TMPDIR at the end anyway; said, never swallowed silently.
            Console.Error.WriteLine($"CliSandbox: {Root} not removed: {e.Message}");
        }
    }
}
