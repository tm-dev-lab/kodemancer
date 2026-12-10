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

    public string Home { get; }

    public string Repo { get; }

    public Dictionary<string, string> Env { get; } = new(StringComparer.Ordinal);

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
            { "id": "claude", "protocol": "anthropic", "keyRef": "env:KM_TEST_ANTHROPIC" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "keyRef": "env:KM_TEST_OPENAI" }
          ],
          "tiers": {
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    public CliHost Host(IConsoleInput? input = null, Func<IModelBackend>? backend = null, bool windows = false,
        TimeSpan? approvalTimeout = null, ToolResolver? tools = null, bool waitForApprovals = false) => new()
    {
        Out = Out,
        Err = Err,
        Input = input ?? new ScriptedInput(false),
        GetEnv = name => Env.GetValueOrDefault(name),
        IsWindows = windows,
        BackendOverride = backend is null ? null : _ => backend(),
        CurrentDirectory = Root,
        ApprovalTimeout = waitForApprovals ? null : approvalTimeout ?? TimeSpan.FromSeconds(5),
        Tools = tools is null ? () => ToolResolver.System : () => tools,
    };

    public void Dispose()
    {
        Out.Dispose();
        Err.Dispose();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole TMPDIR at the end anyway
        }
    }
}
