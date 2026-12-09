using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Evals;

/// <summary>What an agent run reports back to the eval harness.</summary>
public sealed record AgentRunResult(int Steps, Usage Usage, string? Error);

/// <summary>
/// Seam between the eval harness and whatever drives the model. <see cref="LoopAgentRunner"/> runs
/// the real agent loop and tools; <see cref="ScriptedWriteRunner"/> is the minimal write-only stand-in.
/// </summary>
public interface IAgentRunner
{
    /// <summary>Capabilities this runner offers; scenarios whose <c>requires</c> are not covered are skipped.</summary>
    IReadOnlySet<string> Capabilities { get; }

    Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken);

    /// <summary>Runs with the scenario's proof commands, which run without a prompt; runners without commands ignore them.</summary>
    Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, IReadOnlyList<string> proof, CancellationToken cancellationToken) =>
        RunAsync(task, workspace, backend, cancellationToken);
}
