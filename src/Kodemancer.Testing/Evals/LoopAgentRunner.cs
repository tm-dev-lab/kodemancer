using System.Globalization;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// The eval harness runner backed by the real agent loop (M1-07) and the real tools: the file tools
/// with the read-before-write ledger (LTP-045), and <c>run_command</c> through the real permission
/// gate in Allowlist mode. Nothing asks a human: every command that needs approval is denied at once.
/// The one command that runs without a prompt is the project test command (LTP-074 a),
/// <c>&lt;python launcher&gt; -m unittest discover -s tests -t .</c>: Python is an interpreter, so an allowlist
/// pattern can never make it Allow (LTP-070).
/// Runs as the Developer. The model is whatever backend the scenario supplies (the fake provider in tests).
/// </summary>
public sealed class LoopAgentRunner : IAgentRunner
{
    public const string AgentLoopCapability = "agent-loop";

    /// <summary>
    /// Set when a Python 3 launcher was found (<see cref="PythonLauncher"/>: <c>python3</c>, <c>python</c> or
    /// <c>py -3</c>); the Python scenarios run it as a tool and as a check. The id names the language version, not
    /// the program.
    /// </summary>
    public const string PythonCapability = "python3";

    public const string BaseSystemPrompt =
        "You are a coding agent working in a repository. Use the tools to read, change and test the code. "
        + "Read a file before you overwrite it. When the task is done, reply without tool calls with a short summary.";

    private static long _runs;

    private readonly IModelBackend? _backend;
    private readonly Func<AgentLoopOptions, AgentLoopOptions>? _configure;

    /// <summary>A runner with the Python launcher detected on this machine (<see cref="PythonLauncher.Detected"/>).</summary>
    /// <param name="maxSteps">The step ceiling of each run.</param>
    /// <param name="backend">
    /// A backend that replaces the scenario's scripted one (the CLI's <c>eval</c> against a real model); null uses
    /// the backend the harness passes in.
    /// </param>
    /// <param name="configure">Adjusts the loop options (model id, effort, limits of a real model).</param>
    public LoopAgentRunner(int maxSteps = 30, IModelBackend? backend = null, Func<AgentLoopOptions, AgentLoopOptions>? configure = null)
        : this(PythonLauncher.Detected, maxSteps, backend, configure)
    {
    }

    /// <param name="python">The Python 3 launcher; null when none (the Python scenarios are then skipped).</param>
    /// <param name="maxSteps">The step ceiling of each run.</param>
    /// <param name="backend">A backend that replaces the scenario's scripted one; null uses the harness's.</param>
    /// <param name="configure">Adjusts the loop options.</param>
    public LoopAgentRunner(PythonLauncher? python, int maxSteps = 30, IModelBackend? backend = null, Func<AgentLoopOptions, AgentLoopOptions>? configure = null)
    {
        Python = python;
        MaxSteps = maxSteps;
        _backend = backend;
        _configure = configure;
        var caps = new HashSet<string>(StringComparer.Ordinal) { AgentLoopCapability };
        if (python is not null)
        {
            caps.Add(PythonCapability);
        }
        Capabilities = caps;
        TestCommand = TestCommandFor(python);
        SystemPrompt = TestCommand is null
            ? BaseSystemPrompt
            : BaseSystemPrompt + $" Python 3 is `{python!.Display}`. Run the tests with exactly `{TestCommand}`; other commands are denied.";
    }

    /// <summary>The Python 3 launcher of this runner, or null.</summary>
    public PythonLauncher? Python { get; }

    /// <summary>The project test command of the eval workspaces (LTP-074 a), or null without a launcher.</summary>
    public string? TestCommand { get; }

    /// <summary>The system prompt (names the Python launcher, so a real model does not guess <c>python3</c>).</summary>
    public string SystemPrompt { get; }

    /// <summary>The scenarios' test command for a launcher: <c>&lt;launcher&gt; -m unittest discover -s tests -t .</c>.</summary>
    public static string? TestCommandFor(PythonLauncher? python) =>
        python is null ? null : $"{python.Display} -m unittest discover -s tests -t .";

    public int MaxSteps { get; }

    public IReadOnlySet<string> Capabilities { get; }

    public async Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken)
    {
        backend = _backend ?? backend;
        ArgumentNullException.ThrowIfNull(backend);
        var run = Interlocked.Increment(ref _runs).ToString(CultureInfo.InvariantCulture);
        var context = ToolContext.ForWorkspace(workspace);
        var gate = new PolicyCommandGate(
            new InMemoryPolicyStore(CommandPolicy.Empty with { TestCommand = TestCommand }),
            new DenyingApprovalBroker(),
            new RecordingEventSink(),
            () => new ApprovalContext("eval", run, AgentRole.Developer));
        var tools = FileTools.All().Append(new RunCommandTool(CommandRunners.ForCurrentOs(), gate,
            new RunCommandOptions { DefaultTimeout = TimeSpan.FromSeconds(120), MaxTimeout = TimeSpan.FromSeconds(120) }));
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
        var result = await loop.RunAsync([ChatMessage.System(SystemPrompt), ChatMessage.User(task)], cancellationToken)
            .ConfigureAwait(false);
        var error = result.Outcome is LoopOutcome.Final ? null : result.Outcome.StopCode;
        return new AgentRunResult(result.Steps, result.Usage, error);
    }

    /// <summary>No human in an eval run: every approval request is denied at once (LTP-076 deny semantics).</summary>
    private sealed class DenyingApprovalBroker : IApprovalBroker
    {
        public Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct) =>
            Task.FromResult(ApprovalOutcome.Denied("no human in eval runs"));

        public ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision) => new(ResolveStatus.NotFound);

        public int StopExecution(string projectId, string executionId) => 0;

        public bool HasRunGrant(string projectId, string runId, string grantKey) => false;

        public void EndRun(string projectId, string runId)
        {
        }

        public IReadOnlyList<PendingApproval> Pending(string projectId) => [];
    }
}
