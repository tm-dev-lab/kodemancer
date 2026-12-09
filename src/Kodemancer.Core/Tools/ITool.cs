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
    /// LTP-018: the permission layer refused the call (policy Deny, human deny or timeout, privilege
    /// escalation). The loop counts denials by this flag, never by message text. Structural refusals
    /// (path outside the root, forbidden flag, tool not permitted for the role) are plain errors.
    /// </summary>
    public bool PermissionDenied { get; init; }

    public static ToolOutput Denied(string message) => Error(message) with { PermissionDenied = true };

    public ToolResultPart ToPart(string callId) => new(callId, Content, IsError);
}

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

    public static ToolContext ForWorkspace(string root) => new(new PathSandbox(root), new FileLedger());
}
