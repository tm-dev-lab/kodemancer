using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools.Commands.Helper;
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

    /// <summary>M1-18c: where the PowerShell 7 shell helper is; tests and hosts may point elsewhere.</summary>
    public ShellHelperLocator ShellHelper { get; init; } = ShellHelperLocator.Default;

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
/// <c>run_command</c> (M1-18c): a PowerShell 7 line. The gate parses it into a <see cref="ShellPlan"/> and checks every
/// part (M1-18b); approval wait time is outside the time limit (LTP-059). The line then runs in Kodemancer's own
/// PowerShell 7.6 helper, started like any command: fresh temp folder, explicit environment, NUL stdin, Job Object with
/// the LTP-063 caps and whole-tree kill (LTP-059..LTP-065). The helper re-parses the text and refuses a plan whose hash
/// differs from the gate's. A working directory inside <c>.git</c> is refused before the gate (LTP-041).
/// </summary>
public sealed class RunCommandTool : ITool
{
    /// <summary>What the model reads: PowerShell 7 syntax with a short crib (M1-18a spike facts). Kept short; tested.</summary>
    public const string Description =
        "Run a PowerShell 7 command line in the workspace (Kodemancer's own PowerShell 7.6: no profile, built-in modules only). "
        + "Use PowerShell syntax, not bash or cmd. Pipes, redirects, `;`, `&&` and `||` between commands work; each part is checked "
        + "and may ask the user. Crib: `$env:X='v'; cmd` (not `X=v cmd`); `Remove-Item -Recurse -Force dir` (not `rm -rf`); "
        + "`cmd; if (-not $?) { exit 1 }` (not `cmd || exit 1`, which fails). Exit status: `exit N`, else the last command's "
        + "(a program's own code). Keep paths inside the workspace. Output: exit status, stdout, stderr (long output keeps its start and end).";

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
        Description,
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["command"],"properties":{
          "command":{"type":"string","description":"A PowerShell 7 command line, e.g. `dotnet test` or `git log --oneline | Select-Object -First 5`."},
          "cwd":{"type":"string","description":"Working directory relative to the workspace root. Defaults to '.'."},
          "timeout_s":{"type":"integer","minimum":1,"description":"Time limit in seconds; capped by the configuration."}}}
        """));

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var command = ToolArgs.Text(args, "command", required: true, out var err);
        var cwdArg = err is null ? ToolArgs.Text(args, "cwd", required: false, out err) : null;
        var timeoutS = err is null ? ToolArgs.PositiveInt(args, "timeout_s", out err) : null;
        if (err is not null || command is null)
        {
            return ToolOutput.Error(err ?? "command is required");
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
        if (WorkingDirectoryRules.Check(ctx.Sandbox.Root, cwdPath) is { } cwdError)
        {
            return ToolOutput.Error(cwdError);
        }
        var windows = OperatingSystem.IsWindows();
        var tempDir = Path.Combine(_options.TempRoot ?? Path.GetTempPath(), "km-cmd-" + Guid.NewGuid().ToString("N"));
        var env = CommandEnvironment.Build(
            _options.HostEnvironment ?? Environment.GetEnvironmentVariables(), tempDir, windows, _options.ExtraEnvironment, _options.ScrubVariables);
        var request = new ShellGateRequest(command, cwdPath.Relative, ctx.Sandbox.Root, env);
        var decision = await _gate.CheckShellAsync(request, ct).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            // LTP-018: a counted denial, except the LTP-058 elevation guidance and structural refusals.
            return decision.IsDenial
                ? ToolOutput.Denied("command not permitted: " + (decision.Reason ?? "denied"), decision.Code)
                : ToolOutput.Error("command not run: " + (decision.Reason ?? "refused"));
        }
        if (decision.PlanHash is not { } planHash || !ShellPlanHash.IsWellFormed(planHash))
        {
            return ToolOutput.Error("command not run: the permission check returned no plan to run (fail closed)");
        }
        // After the gate, so approvals behave the same where the helper is missing.
        var helper = _options.ShellHelper.Locate();
        if (!helper.TryGetValue(out var helperPath))
        {
            return ToolOutput.Error(helper.Error);
        }
        var timeout = timeoutS is { } s ? TimeSpan.FromSeconds(s) : _options.DefaultTimeout;
        if (timeout > _options.MaxTimeout)
        {
            timeout = _options.MaxTimeout;
        }
        var commandFile = Path.Combine(tempDir, ShellHelperProtocol.CommandFileName);
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(commandFile, command, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteTemp(tempDir);
            return ToolOutput.Error($"could not create the command's temp folder: {ex.Message}");
        }
        try
        {
            var nonce = ShellHelperProtocol.NewNonce();
            var spec = new CommandSpec(helperPath, ShellHelperProtocol.Arguments(commandFile, planHash, nonce), cwdPath.Real, env)
            {
                Timeout = timeout,
                Limits = _options.Limits,
                OnProgress = _options.OnProgress,
                HeartbeatInterval = _options.HeartbeatInterval,
            };
            var result = await _runner.RunAsync(spec, ct).ConfigureAwait(false);
            if (result.Termination == CommandTermination.StartFailed)
            {
                return ToolOutput.Error(result.StartError ?? "the command could not be started");
            }
            return ShellHelperProtocol.RefusalOf(result, nonce) is { } refusal
                ? ToolOutput.Error($"{ShellHelperProtocol.Code(refusal.Refusal)}: {refusal.Message}")
                : ToolOutput.Ok(CommandOutputFormatter.Format(result)) with { Command = Facts(result) };
        }
        finally
        {
            DeleteTemp(tempDir);
        }
    }

    /// <summary>M3-22b: the facts the session log keeps for a line that ran.</summary>
    private static CommandFacts Facts(CommandResult result) =>
        new(result.ExitCode, JsonNamingPolicy.SnakeCaseLower.ConvertName(result.Termination.ToString()), (long)result.Duration.TotalMilliseconds);

    private static void DeleteTemp(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"run_command temp folder `{dir}` was not removed: {ex.Message}");
        }
    }
}
