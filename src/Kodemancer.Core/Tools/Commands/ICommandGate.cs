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

    /// <summary>Not run, with guidance, and not a denial for LTP-018 (LTP-058 Kodemancer override: elevation).</summary>
    public static CommandGateDecision Refuse(string reason) => new(false, reason) { IsDenial = false };

    /// <summary>A refusal that counts for LTP-018.</summary>
    public bool IsDenial { get; init; } = true;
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

/// <summary>
/// Allows everything a gate may allow without a human. For tests. A command that must ask the human
/// (an out-of-root argument, market audit Q7) is refused here, since there is no human to ask.
/// </summary>
public sealed class AllowAllCommandGate : ICommandGate
{
    public static AllowAllCommandGate Instance { get; } = new();

    public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(request.Command.OutsideRoot is { } outside
            ? CommandGateDecision.Refuse(outside + "; no human is available to approve it")
            : CommandGateDecision.Allow);
    }
}
