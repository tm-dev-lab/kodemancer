using System.Collections;
using System.Diagnostics;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>Configuration of <c>run_command</c>, set by the host app, not by the model.</summary>
public sealed record RunCommandOptions
{
    /// <summary>LTP-059: 300 s by default.</summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>Upper bound for the model's <c>timeout_s</c>.</summary>
    public TimeSpan MaxTimeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>LTP-063 caps; a project override may only lower them (<see cref="ResourceLimits.Lower"/>).</summary>
    public ResourceLimits Limits { get; init; } = ResourceLimits.ForThisMachine();

    /// <summary>Direct by default; PowerShell only when the host app opts in.</summary>
    public CommandHost Host { get; init; } = CommandHost.Direct;

    /// <summary>Where per-command temp folders are made; defaults to the system temp folder.</summary>
    public string? TempRoot { get; init; }

    /// <summary>Host environment the allowlist reads from; defaults to this process's environment.</summary>
    public IDictionary? HostEnvironment { get; init; }

    /// <summary>Exact variable names never passed to commands (the app's own key variables), on top of the generic secret-name filter (M1-16).</summary>
    public IReadOnlyList<string> ScrubVariables { get; init; } = [];

    /// <summary>Caller-trusted additions to the child environment.</summary>
    public IReadOnlyDictionary<string, string>? ExtraEnvironment { get; init; }

    /// <summary>LTP-065 heartbeat sink (UI). Receives byte counts and complete lines only.</summary>
    public Action<CommandProgress>? OnProgress { get; init; }

    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// <c>run_command</c>: tokenize (LTP-053), check and resolve (LTP-054), ask the gate (M1-06 seam),
/// then run in a fresh temp folder with the explicit environment and limits (LTP-059..LTP-065).
/// </summary>
public sealed class RunCommandTool : ITool
{
    private readonly ICommandRunner _runner;
    private readonly ICommandGate _gate;
    private readonly RunCommandOptions _options;

    public RunCommandTool(ICommandRunner runner, ICommandGate gate, RunCommandOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(gate);
        _runner = runner;
        _gate = gate;
        _options = options ?? new RunCommandOptions();
    }

    public string Name => "run_command";

    public bool IsReadOnly => false;

    public ToolDefinition Definition { get; } = new(
        "run_command",
        "Run a program in the workspace without a shell. The command is split on whitespace; quotes group words; "
        + "there are no pipes, redirections, variables or globbing. Keep paths in arguments inside the workspace; a path outside it asks the user first. "
        + "Output is the exit status, stdout and stderr (long output keeps its start and end).",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["command"],"properties":{
          "command":{"type":"string","description":"Program and arguments, e.g. `dotnet test` or `git status`."},
          "cwd":{"type":"string","description":"Working directory relative to the workspace root. Defaults to '.'."},
          "timeout_s":{"type":"integer","minimum":1,"description":"Time limit in seconds; capped by the configuration."}}}
        """));

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var command = ToolArgs.Text(args, "command", required: true, out var err);
        var cwdArg = err is null ? ToolArgs.Text(args, "cwd", required: false, out err) : null;
        var timeoutS = err is null ? ToolArgs.PositiveInt(args, "timeout_s", out err) : null;
        if (err is not null)
        {
            return ToolOutput.Error(err);
        }
        var tokens = CommandTokenizer.Tokenize(command);
        if (!tokens.TryGetValue(out var tokenList))
        {
            return ToolOutput.Error(tokens.Error);
        }
        var cwd = ctx.Sandbox.Resolve(cwdArg ?? ".");
        if (!cwd.TryGetValue(out var cwdPath))
        {
            return ToolOutput.Error(cwd.Error);
        }
        if (FileKind.Of(cwdPath.Real) != EntryKind.Directory)
        {
            return ToolOutput.Error($"cwd `{cwdPath.Relative}` is not a directory");
        }
        var windows = OperatingSystem.IsWindows();
        var tempDir = Path.Combine(_options.TempRoot ?? Path.GetTempPath(), "km-cmd-" + Guid.NewGuid().ToString("N"));
        var env = CommandEnvironment.Build(
            _options.HostEnvironment ?? Environment.GetEnvironmentVariables(), tempDir, windows, _options.ExtraEnvironment, _options.ScrubVariables);
        var prepared = CommandPreparer.Prepare(tokenList, _options.Host, ctx.Sandbox.Root, cwdPath.Real, env, windows);
        if (!prepared.TryGetValue(out var cmd))
        {
            return ToolOutput.Error(prepared.Error);
        }
        var decision = await _gate.CheckAsync(new CommandGateRequest(cmd, cwdPath.Relative, command, ctx.Sandbox.Root), ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            // LTP-018: a counted denial, except the LTP-058 elevation guidance (Kodemancer override).
            return decision.IsDenial
                ? ToolOutput.Denied("command not permitted: " + (decision.Reason ?? "denied"))
                : ToolOutput.Error("command not run: " + (decision.Reason ?? "refused"));
        }
        var timeout = timeoutS is { } s ? TimeSpan.FromSeconds(s) : _options.DefaultTimeout;
        if (timeout > _options.MaxTimeout)
        {
            timeout = _options.MaxTimeout;
        }
        try
        {
            Directory.CreateDirectory(tempDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolOutput.Error($"could not create the command's temp folder: {ex.Message}");
        }
        try
        {
            var spec = new CommandSpec(cmd.Program, cmd.Arguments, cwdPath.Real, env)
            {
                Timeout = timeout,
                Limits = _options.Limits,
                OnProgress = _options.OnProgress,
                HeartbeatInterval = _options.HeartbeatInterval,
                IsBatchFile = cmd.IsShellWrapper,
            };
            var result = await _runner.RunAsync(spec, ct).ConfigureAwait(false);
            return result.Termination == CommandTermination.StartFailed
                ? ToolOutput.Error(result.StartError ?? "the command could not be started")
                : ToolOutput.Ok(CommandOutputFormatter.Format(result));
        }
        finally
        {
            DeleteTemp(tempDir);
        }
    }

    private static void DeleteTemp(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"run_command temp folder `{dir}` was not removed: {ex.Message}");
        }
    }
}
