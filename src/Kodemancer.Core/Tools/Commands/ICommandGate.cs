namespace Kodemancer.Core.Tools.Commands;

/// <summary>What the permission layer sees: the prepared command and where it runs.</summary>
/// <param name="Command">Tokens, resolved program, arguments and host.</param>
/// <param name="WorkingDirectory">Working directory relative to the workspace root (<c>.</c> for the root).</param>
/// <param name="CommandText">The command exactly as the model wrote it; grant keys and "always" use it (LTP-072, LTP-073).</param>
/// <param name="Root">Canonical workspace root; null when unknown (the gate then fails closed on path facts).</param>
public sealed record CommandGateRequest(PreparedCommand Command, string WorkingDirectory, string? CommandText = null, string? Root = null);

/// <summary>Allow, or deny with a model-facing reason.</summary>
public sealed record CommandGateDecision(bool Allowed, string? Reason)
{
    public static CommandGateDecision Allow { get; } = new(true, null);

    public static CommandGateDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// The permission seam for <c>run_command</c>. M1-06 plugs allow/deny rules, the git and search
/// whitelists (LTP-055..LTP-058) and approvals in here. It runs after the structural checks and
/// before the process starts, so approval wait time is never counted against the time limit (LTP-059).
/// </summary>
public interface ICommandGate
{
    ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct);
}

/// <summary>Allows everything. For tests and until M1-06 provides the real gate.</summary>
public sealed class AllowAllCommandGate : ICommandGate
{
    public static AllowAllCommandGate Instance { get; } = new();

    public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct) =>
        ValueTask.FromResult(CommandGateDecision.Allow);
}
