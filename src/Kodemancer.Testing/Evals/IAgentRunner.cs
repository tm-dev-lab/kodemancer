using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Evals;

/// <summary>What an agent run reports back to the eval harness.</summary>
public sealed record AgentRunResult(int Steps, Usage Usage, string? Error);

/// <summary>
/// Seam between the eval harness and whatever drives the model. The agent loop (M1-07) will
/// implement it; until then <see cref="ScriptedWriteRunner"/> does.
/// </summary>
public interface IAgentRunner
{
    /// <summary>Capabilities this runner offers; scenarios whose <c>requires</c> are not covered are skipped.</summary>
    IReadOnlySet<string> Capabilities { get; }

    Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken);
}
