using System.Globalization;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;
using Kodemancer.PowerShell;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// The eval harness runner backed by the real agent loop (M1-07) and the real tools: the file tools
/// with the read-before-write ledger (LTP-045), and <c>run_command</c> through the real permission
/// gate in Allowlist mode. Nothing asks a human: every command that needs approval is denied at once.
/// The only commands that run without a prompt are the scenario's proof commands, granted as the project test
/// command (LTP-074 a): an allowlist pattern can never make an interpreter Allow (LTP-070). CommandPolicy holds one
/// test command, so a scenario has at most one proof command until the grant moves to the run (M1-15).
/// Runs as the Developer. The model is whatever backend the scenario supplies (the fake provider in tests).
/// </summary>
public sealed class LoopAgentRunner : IAgentRunner
{
    public const string AgentLoopCapability = "agent-loop";

    public const string BaseSystemPrompt =
        "You are a coding agent working in a repository. Use the tools to read, change and test the code. "
        + "Read a file before you overwrite it. When the task is done, reply without tool calls with a short summary.";

    private static long _runs;

    private readonly IModelBackend? _backend;
    private readonly Func<AgentLoopOptions, AgentLoopOptions>? _configure;
    private readonly IReadOnlyList<string> _scrubVariables;

    /// <param name="maxSteps">The step ceiling of each run.</param>
    /// <param name="backend">
    /// A backend that replaces the scenario's scripted one (the CLI's <c>eval</c> against a real model); null uses
    /// the backend the harness passes in.
    /// </param>
    /// <param name="configure">Adjusts the loop options (model id, effort, limits of a real model).</param>
    /// <param name="scrubVariables">
    /// M1-16: exact variable names never passed to agent commands (the variables holding the app's own provider keys).
    /// </param>
    public LoopAgentRunner(int maxSteps = 30, IModelBackend? backend = null, Func<AgentLoopOptions, AgentLoopOptions>? configure = null,
        IReadOnlyList<string>? scrubVariables = null)
    {
        MaxSteps = maxSteps;
        _backend = backend;
        _configure = configure;
        _scrubVariables = scrubVariables ?? [];
        Capabilities = new HashSet<string>(StringComparer.Ordinal) { AgentLoopCapability };
    }

    /// <summary>The system prompt of a run; it names the proof commands, so a real model does not guess them.</summary>
    public static string SystemPromptFor(IReadOnlyList<string> proof) => proof is not { Count: > 0 }
        ? BaseSystemPrompt
        : BaseSystemPrompt + $" Prove the change with exactly {string.Join(" and ", proof.Select(p => $"`{p}`"))}; other commands are denied.";

    public int MaxSteps { get; }

    public IReadOnlySet<string> Capabilities { get; }

    /// <summary>A run without proof commands.</summary>
    public Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken) =>
        RunAsync(task, workspace, backend, [], cancellationToken);

    /// <summary>A run whose only prompt-free commands are <paramref name="proof"/> (LTP-074 a).</summary>
    public async Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, IReadOnlyList<string> proof, CancellationToken cancellationToken)
    {
        backend = _backend ?? backend;
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(proof);
        var run = Interlocked.Increment(ref _runs).ToString(CultureInfo.InvariantCulture);
        // M1-20: no human in the eval harness, so protected file writes are denied (the default write gate).
        var context = ToolContext.ForWorkspace(workspace);
        var gate = new PolicyCommandGate(
            new InMemoryPolicyStore(CommandPolicy.Empty),
            new DenyingApprovalBroker(),
            new RecordingEventSink(),
            () => new ApprovalContext("eval", run, AgentRole.Developer) { ProofCommands = proof })
        {
            ShellParser = ShellParser.Instance,
        };
        var tools = FileTools.All().Append(new RunCommandTool(CommandRunners.ForCurrentOs(), gate,
            new RunCommandOptions
            {
                DefaultTimeout = TimeSpan.FromSeconds(120),
                MaxTimeout = TimeSpan.FromSeconds(120),
                ScrubVariables = _scrubVariables,
            }));
        var sessionId = "developer:eval:" + run;
        var options = new AgentLoopOptions
        {
            Role = AgentRole.Developer,
            Model = "fake",
            MaxSteps = MaxSteps,
            SessionId = sessionId,
            Spill = new FileOutputSpillStore(context.Sandbox.Root, sessionId),
        };
        var loop = new AgentLoop(backend, new ToolRegistry(tools), context, _configure is null ? options : _configure(options));
        var result = await loop.RunAsync([ChatMessage.System(SystemPromptFor(proof)), ChatMessage.User(task)], cancellationToken)
            .ConfigureAwait(false);
        var error = result.Outcome is LoopOutcome.Final ? null : result.Outcome.StopCode;
        return new AgentRunResult(result.Steps, result.Usage, error);
    }

    /// <summary>No human in an eval run: every approval request is denied at once (LTP-076 deny semantics).</summary>
    private sealed class DenyingApprovalBroker : IApprovalBroker
    {
        public Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct) =>
            Task.FromResult(ApprovalOutcome.Denied("no human in eval runs"));

        public ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision) => new(ResolveStatus.NotPending);

        public int StopExecution(string projectId, string executionId) => 0;

        public bool HasRunGrant(string projectId, string runId, string grantKey) => false;

        public void EndRun(string projectId, string runId)
        {
        }

        public IReadOnlyList<PendingApproval> Pending(string projectId) => [];
    }
}
