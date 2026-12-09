using System.Diagnostics;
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
/// gate in Allowlist mode. Nothing asks a human: a command off the allowlist is denied at once.
/// Runs as the Developer. The model is whatever backend the scenario supplies (the fake provider in tests).
/// </summary>
public sealed class LoopAgentRunner : IAgentRunner
{
    public const string AgentLoopCapability = "agent-loop";

    /// <summary>Set when a working <c>python3</c> is on PATH (the Python scenarios run it as a tool and as a check).</summary>
    public const string PythonCapability = "python3";

    /// <summary>Allowlist of the eval projects (LTP-071 globs).</summary>
    public static IReadOnlyList<string> AllowedCommands { get; } = ["python3 -m unittest *", "python3 -m py_compile *"];

    public const string SystemPrompt =
        "You are a coding agent working in a repository. Use the tools to read, change and test the code. "
        + "Read a file before you overwrite it. When the task is done, reply without tool calls with a short summary.";

    private static readonly Lazy<bool> HasPython = new(ProbePython);
    private static long _runs;

    public LoopAgentRunner(int maxSteps = 30)
    {
        MaxSteps = maxSteps;
        var caps = new HashSet<string>(StringComparer.Ordinal) { AgentLoopCapability };
        if (HasPython.Value)
        {
            caps.Add(PythonCapability);
        }
        Capabilities = caps;
    }

    public int MaxSteps { get; }

    public IReadOnlySet<string> Capabilities { get; }

    public async Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var run = Interlocked.Increment(ref _runs).ToString(CultureInfo.InvariantCulture);
        var context = ToolContext.ForWorkspace(workspace);
        var gate = new PolicyCommandGate(
            new InMemoryPolicyStore(new CommandPolicy(AllowedCommands)),
            new DenyingApprovalBroker(),
            new RecordingEventSink(),
            () => new ApprovalContext("eval", run, AgentRole.Developer));
        var tools = FileTools.All().Append(new RunCommandTool(CommandRunners.ForCurrentOs(), gate,
            new RunCommandOptions { DefaultTimeout = TimeSpan.FromSeconds(120), MaxTimeout = TimeSpan.FromSeconds(120) }));
        var sessionId = "developer:eval:" + run;
        var loop = new AgentLoop(backend, new ToolRegistry(tools), context, new AgentLoopOptions
        {
            Role = AgentRole.Developer,
            Model = "fake",
            MaxSteps = MaxSteps,
            SessionId = sessionId,
            Spill = new FileOutputSpillStore(context.Sandbox.Root, sessionId),
        });
        var result = await loop.RunAsync([ChatMessage.System(SystemPrompt), ChatMessage.User(task)], cancellationToken)
            .ConfigureAwait(false);
        var error = result.Outcome is LoopOutcome.Final ? null : result.Outcome.StopCode;
        return new AgentRunResult(result.Steps, result.Usage, error);
    }

    /// <summary>True when <c>python3 --version</c> exits 0 within 10 s (a Windows store alias does not).</summary>
    private static bool ProbePython()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("python3", "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return false;
            }
            if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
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
