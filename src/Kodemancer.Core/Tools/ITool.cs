using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tools;

/// <summary>A tool the agent can call. Failures are returned as <see cref="ToolOutput.Error"/>, never thrown (LTP-008).</summary>
public interface ITool
{
    string Name { get; }

    ToolDefinition Definition { get; }

    /// <summary>True when the tool never changes the workspace (LTP-039 capability flag).</summary>
    bool IsReadOnly { get; }

    Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct);
}

/// <summary>Text result of a tool. Errors start with <c>error: </c>, a contract read by the compactor (LTP-008, LTP-024).</summary>
public sealed record ToolOutput(string Content, bool IsError)
{
    public const string ErrorPrefix = "error: ";

    public static ToolOutput Ok(string content) => new(content, false);

    public static ToolOutput Error(string message) => new(ErrorPrefix + message, true);

    /// <summary>
    /// LTP-018: the permission layer refused the call (policy Deny, human deny, Stop). The loop counts
    /// denials by this flag, never by message text. Structural refusals (malformed option, tool not
    /// permitted for the role) and the elevation guidance (LTP-058 Kodemancer override, spawn error 740)
    /// are plain errors.
    /// </summary>
    public bool PermissionDenied { get; init; }

    public static ToolOutput Denied(string message, string? code = null) => Error(message) with { PermissionDenied = true, DenialCode = code };

    /// <summary>M3-22b: the stable code of a denial, for the session log (the model reads only the message).</summary>
    public string? DenialCode { get; init; }

    /// <summary>Set by <c>request_host_setup</c>: the loop ends the run as <see cref="LoopOutcome.HostSetupNeeded"/> (Decision Log Q2).</summary>
    public HostSetupRequest? HostSetup { get; init; }

    /// <summary>M3-22b: set by <c>run_command</c> once the line ran: its exit code, how it ended and how long it took (session logs).</summary>
    public CommandFacts? Command { get; init; }

    public ToolResultPart ToPart(string callId) => new(callId, Content, IsError);
}

/// <summary>M3-22b: what a command that ran ended with, for the session log (the text the model reads is unchanged).</summary>
/// <param name="Termination">The <c>CommandTermination</c> name in snake case (<c>exited</c>, <c>timed_out</c>...).</param>
public sealed record CommandFacts(int? ExitCode, string Termination, long DurationMs);

/// <summary>Per-session state shared by tools: the workspace sandbox and the read ledger (LTP-045).</summary>
public sealed class ToolContext
{
    public ToolContext(PathSandbox sandbox, FileLedger ledger)
    {
        Sandbox = sandbox;
        Ledger = ledger;
    }

    public PathSandbox Sandbox { get; }

    public FileLedger Ledger { get; }

    /// <summary>M1-20: asked before a write under a protected path. Defaults to no human (denied).</summary>
    public IWriteGate WriteGate { get; set; } = NoHumanWriteGate.Instance;

    /// <summary>M2-07: asked before every write (the task scope); null allows every path the sandbox allows.</summary>
    public IWriteGate? ScopeGate { get; set; }

    public static ToolContext ForWorkspace(string root) => new(new PathSandbox(root), new FileLedger());
}
