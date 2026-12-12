using Kodemancer.Core.Permissions.Shell;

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

    /// <summary>M3-22b: the session log's reason code of a denial: a rule of the policy refused the command.</summary>
    public const string PolicyDenied = "policy_denied";

    /// <summary>M3-22b: the command needed an approval and it was refused (the person, or no one to ask).</summary>
    public const string ApprovalDenied = "approval_denied";

    public static CommandGateDecision Deny(string reason, string code = PolicyDenied) => new(false, reason) { Code = code };

    /// <summary>Not run, with guidance, and not a denial for LTP-018 (LTP-058 Kodemancer override: elevation).</summary>
    public static CommandGateDecision Refuse(string reason) => new(false, reason) { IsDenial = false };

    /// <summary>M3-22b: why a denial happened, as a stable code for the session log (<see cref="PolicyDenied"/>, <see cref="ApprovalDenied"/>
    /// or the approver's own code); null for an allow or a refusal.</summary>
    public string? Code { get; init; }

    /// <summary>A refusal that counts for LTP-018.</summary>
    public bool IsDenial { get; init; } = true;

    /// <summary>
    /// M1-18c: on an Allow of a shell line, the <see cref="ShellPlanHash"/> of the plan the gate checked. <c>run_command</c>
    /// passes exactly this to the shell helper, which refuses to run a text whose plan hashes otherwise.
    /// </summary>
    public string? PlanHash { get; init; }
}

/// <summary>
/// The permission seam for <c>run_command</c>. M1-06 plugs allow/deny rules, the git and search
/// whitelists (LTP-055..LTP-058) and approvals in here. It runs after the structural checks and
/// before the process starts, so approval wait time is never counted against the time limit (LTP-059).
/// </summary>
public interface ICommandGate
{
    /// <summary>One program and its argument vector, spawned directly (proof commands, BLUEPRINT section 4).</summary>
    ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct);

    /// <summary>
    /// M1-18c: a PowerShell 7 line for <c>run_command</c>. An Allow MUST carry <see cref="CommandGateDecision.PlanHash"/>;
    /// <c>run_command</c> refuses an Allow without one (fail closed).
    /// </summary>
    ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct);
}

/// <summary>
/// Allows everything a gate may allow without a human. For tests. A command that must ask the human
/// (an out-of-root argument, practice Q7) is refused here, since there is no human to ask. Shell lines
/// are parsed with <paramref name="parser"/> (the hash of the plan rides on the Allow); without one they are refused.
/// </summary>
public sealed class AllowAllCommandGate(IShellParser? parser = null) : ICommandGate
{
    public static AllowAllCommandGate Instance { get; } = new();

    public ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (parser is null)
        {
            return ValueTask.FromResult(CommandGateDecision.Refuse("no shell parser is available"));
        }
        var parsed = parser.Parse(request.Text);
        return ValueTask.FromResult(parsed.TryGetValue(out var plan)
            ? CommandGateDecision.Allow with { PlanHash = ShellPlanHash.Compute(plan) }
            : CommandGateDecision.Refuse(parsed.Error.Message));
    }

    public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(request.Command.OutsideRoot is { } outside
            ? CommandGateDecision.Refuse(outside + "; no human is available to approve it")
            : CommandGateDecision.Allow);
    }
}
