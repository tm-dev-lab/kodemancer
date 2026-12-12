using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>What the host wires once per run: the model, the permission seams and the Git identity.</summary>
public sealed record ExecutorHost
{
    public required IModelBackend Backend { get; init; }

    public required string Model { get; init; }

    /// <summary>M3-22d: the effort the tier is bound with (display: the tries line); the loop's own comes from <see cref="Configure"/>.</summary>
    public Effort? Effort { get; init; }

    /// <summary>M3-22d: the catalog's display name of <see cref="Model"/>; null when the catalog names none.</summary>
    public string? ModelName { get; init; }

    public string Connection { get; init; } = "";

    /// <summary>Prices each call for the spend log and the cost cap; required when the task budget has a USD cap.</summary>
    public Func<Usage, UsdCost>? Pricer { get; init; }

    /// <summary>The project's command settings, called with the MAIN repository's path (never the worktree's).</summary>
    public required Func<string, IPolicyStore> PolicyFor { get; init; }

    /// <summary>The human, when a terminal or UI can answer; null parks the task at the first approval request.</summary>
    public IApprovalBroker? Human { get; init; }

    public IPermissionEventSink Events { get; init; } = new RecordingEventSink();

    /// <summary>The run_command line parser (the PowerShell project); null refuses every shell line.</summary>
    public IShellParser? Shell { get; init; }

    public ICommandRunner Runner { get; init; } = CommandRunners.ForCurrentOs();

    public RunCommandOptions Commands { get; init; } = new();

    /// <summary>Resolved on the main repository (DLV-084); signs the leftovers commit.</summary>
    public required GitIdentity Identity { get; init; }

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>Host tuning of the loop (steps, effort, window, events); role, model, budget and checks stay the session's.</summary>
    public Func<AgentLoopOptions, AgentLoopOptions>? Configure { get; init; }
}

/// <summary>One executor session of one task.</summary>
/// <param name="TaskBudget">The per-task cap; what <c>spend.jsonl</c> already holds for the task is subtracted.</param>
/// <param name="SpecBudget">The spec cap; the spec's persisted spend is subtracted and the smaller remainder caps the session.</param>
public sealed record ExecutorRequest(
    string MainRepo,
    string SpecId,
    TaskWorktree Worktree,
    string BaseSha,
    BriefInput Brief,
    IReadOnlySet<string> ContestedBefore,
    RunBudget? TaskBudget = null,
    RunBudget? SpecBudget = null)
{
    /// <summary>M3-03: told after each spend line is appended (the runner raises <c>SpendAppended</c>); must not throw.</summary>
    public Action<SpendEntry>? SpendAppended { get; init; }

    /// <summary>
    /// M3-24: the run is Autonomous: no one answers approvals (each is denied and recorded, <see cref="AutonomousApprovalBroker"/>)
    /// and writes outside the scope go ahead for the reviewer to judge (<see cref="ScopeWriteGate"/>).
    /// </summary>
    public bool Autonomous { get; init; }

    /// <summary>
    /// M3-24 (F-02): told of each decision Autonomous mode takes alone during the session, as it is taken, so the runner saves it
    /// at once (a kill or a Pause never loses it). Called inside the broker's lock, one at a time; must not throw.
    /// </summary>
    public Action<AloneDecision>? DecisionTaken { get; init; }

    /// <summary>M3-22j: told of each loop event too (after the host's own listener), for the Board's current step; must not throw.</summary>
    public Action<LoopEvent>? OnLoop { get; init; }
}

public enum ExecutorEnd
{
    /// <summary>A result to prove and review; <see cref="ExecutorOutcome.Gaps"/> holds what is still missing (RPL-020).</summary>
    Submitted,

    /// <summary>Host setup, needs_scope, question or a pending approval: not an attempt (BLUEPRINT 4.1).</summary>
    NeedsYou,

    /// <summary>Stopped without a result (steps, guard, no submission): a new session with the progress block (RPL-022).</summary>
    Interrupted,

    BudgetExceeded,
    Cancelled,
    Failed,
}

/// <summary>How a session ended. The session writes no state: the runner (M2-11) persists this.</summary>
public sealed record ExecutorOutcome(ExecutorEnd End, string Code)
{
    public ExecutorResult? Result { get; init; }

    public IReadOnlyList<string> Gaps { get; init; } = [];

    public NeedsYouKind? NeedsYou { get; init; }

    public string? Detail { get; init; }

    public HostSetupRequest? HostSetup { get; init; }

    /// <summary>RPL-022: the session's own summary, for the next brief.</summary>
    public string? Progress { get; init; }

    /// <summary>DLV-022: the leftovers commit, when there was anything to commit.</summary>
    public string? LeftoverCommit { get; init; }

    public DeliveryError? SpendError { get; init; }

    public AgentLoopResult? Loop { get; init; }

    /// <summary>M3-24 (1): the approvals Autonomous mode denied alone during the session, in order.</summary>
    public IReadOnlyList<AloneDecision> Decisions { get; init; } = [];
}

/// <summary>
/// M2-07: a thin session over the agent loop. The sandbox root is the worktree; command settings come from the main
/// repository; writes pass the scope gate; the task's proof and setup commands run without a prompt (LTP-074 a, M3-22a); the RPL-020 gate
/// re-asks at most twice; afterwards the app commits leftovers (DLV-022), whatever the ending.
/// </summary>
public sealed class ExecutorSession(ExecutorHost host)
{
    public const string LeftoverText = "executor leftovers";

    public async Task<ExecutorOutcome> RunAsync(ExecutorRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var task = request.Brief.Task;
        var spendFile = new DeliveryPaths(request.MainRepo).SpendFile(request.SpecId);
        var budget = Remaining(request.TaskBudget, request.SpecBudget, spendFile, task.Id);
        if (!budget.TryGetValue(out var remaining))
        {
            return budget.Error;
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var parking = new ParkingApprovalBroker(stop);
        var alone = request.Autonomous ? new AutonomousApprovalBroker(host.Clock, request.DecisionTaken) : null;
        IApprovalBroker broker = alone ?? host.Human ?? parking;
        var runId = Guid.NewGuid().ToString("N")[..12];
        var store = host.PolicyFor(request.MainRepo);
        var gate = new PolicyCommandGate(store, broker, host.Events,
            () => new ApprovalContext(request.MainRepo, runId, AgentRole.Developer, task.Id) { ProofCommands = [.. task.Proof, .. task.Setup] }) // M3-22a: setup lines like proof lines (LTP-074 a)
        {
            ShellParser = host.Shell,
            RunOpaqueDoubts = request.Autonomous, // M3-24 F-04/F-07: interpreters and build tools run unattended unless a target is computed
        };
        var context = ToolContext.ForWorkspace(request.Worktree.Path);
        context.WriteGate = gate;
        context.ScopeGate = new ScopeWriteGate(task.Scope, request.Autonomous, request.Brief.Granted); // M3-34
        var submit = new SubmitResultTool();
        ITool[] tools = [.. FileTools.All(), new RunCommandTool(host.Runner, gate, host.Commands), new RequestHostSetupTool(() => store.Load().Policy), submit];
        var expected = new ResultExpectations(task.Criteria.Count, request.Brief.OpenFindings.Select(f => f.Id).ToList(), request.ContestedBefore);
        var sessionId = $"developer:{task.Id}:{runId}";
        var spending = new SpendingBackend(host.Backend, spendFile, usage => new SpendEntry(host.Clock(), request.SpecId, task.Id, "executor",
            host.Connection, host.Model, usage.PromptTokens, usage.CompletionTokens, host.Pricer?.Invoke(usage).Amount ?? 0m), request.SpendAppended);
        var defaults = new AgentLoopOptions { Role = AgentRole.Developer, Model = host.Model };
        var configured = host.Configure?.Invoke(defaults) ?? defaults;
        var options = configured with
        {
            OnEvent = LoopEvents.Both(configured.OnEvent, request.OnLoop), // M3-22j
            Role = AgentRole.Developer,
            Model = host.Model,
            SessionId = sessionId,
            Spill = new FileOutputSpillStore(context.Sandbox.Root, sessionId),
            Budget = remaining,
            Pricer = host.Pricer,
            FinalCheck = new ExecutorFinalCheck(submit, expected, () => HasDiff(request)),
            Reminder = new DeveloperReminder(string.Join("\n", task.Criteria.Select((c, i) => $"{i + 1}. {c}")),
                expected.OpenFindings.Count == 0 ? null : string.Join(", ", expected.OpenFindings)),
        };
        var loop = new AgentLoop(spending, new ToolRegistry(tools), context, options);
        AgentLoopResult result;
        try
        {
            result = await loop.RunAsync([ChatMessage.System(ExecutorPrompt.Text), ChatMessage.User(ExecutorBrief.Build(request.Brief))], stop.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            broker.EndRun(request.MainRepo, runId);
        }
        var outcome = Classify(result, submit.Latest, parking.Parked, expected, () => HasDiff(request)) with
        {
            Loop = result, SpendError = spending.Error, Decisions = alone?.Decisions ?? [],
        };
        var commit = GitCommit.CommitLeftovers(request.Worktree.Path, "refs/heads/" + request.Worktree.Branch,
            $"chore({request.SpecId}): {task.Id} - {LeftoverText}", host.Identity, host.Clock());
        return commit.TryGetValue(out var sha)
            ? outcome with { LeftoverCommit = sha }
            : outcome with { End = ExecutorEnd.Failed, Code = commit.Error.Code, Detail = $"leftovers not committed (DLV-022): {commit.Error}" };
    }

    /// <summary>Maps the loop's ending to the task's (Q9, RPL-022, BLUEPRINT 4.1). Pure apart from the diff probe.</summary>
    internal static ExecutorOutcome Classify(AgentLoopResult loop, ExecutorResult? submitted, ApprovalRequest? parked, ResultExpectations expected, Func<bool> hasDiff)
    {
        if (parked is not null)
        {
            var reason = parked.Reason is null ? "" : $" ({parked.Reason})";
            return new(ExecutorEnd.NeedsYou, "pending_approval") { NeedsYou = NeedsYouKind.PendingApproval, Detail = parked.CommandText + reason };
        }
        switch (loop.Outcome)
        {
            case LoopOutcome.HostSetupNeeded { Request: var setup }:
                return new(ExecutorEnd.NeedsYou, "host_setup_needed") { NeedsYou = NeedsYouKind.HostSetup, HostSetup = setup, Detail = setup.What };
            case LoopOutcome.Final or LoopOutcome.Exhausted when submitted?.NeedsScope is { } scope:
                return new(ExecutorEnd.NeedsYou, "needs_scope") { NeedsYou = NeedsYouKind.NeedsScope, Result = submitted, Detail = $"{string.Join(", ", scope.Paths)}: {scope.Reason}" };
            case LoopOutcome.Final or LoopOutcome.Exhausted when submitted?.Question is { } question:
                return new(ExecutorEnd.NeedsYou, "question") { NeedsYou = NeedsYouKind.Question, Result = submitted, Detail = question.Text };
            case LoopOutcome.Final when submitted is not null:
                return new(ExecutorEnd.Submitted, "submitted") { Result = submitted, Gaps = ExecutorChecks.Gaps(submitted, expected, hasDiff()) };
            case LoopOutcome.Final or LoopOutcome.Exhausted:
                return new(ExecutorEnd.Interrupted, loop.Outcome is LoopOutcome.Final ? "no_result" : loop.Outcome.StopCode) { Result = submitted, Progress = loop.FinalText is { } text ? ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text) : null };
            case LoopOutcome.BudgetExceeded:
                return new(ExecutorEnd.BudgetExceeded, loop.Outcome.StopCode) { Result = submitted };
            case LoopOutcome.Cancelled:
                return new(ExecutorEnd.Cancelled, loop.Outcome.StopCode);
            default:
                return new(ExecutorEnd.Failed, loop.Outcome.StopCode) { Detail = loop.Outcome.ToString() };
        }
    }

    /// <summary>The caps minus the persisted spend (task and spec); nothing left (or a USD cap with no pricer) ends before any call.</summary>
    private Result<RunBudget?, ExecutorOutcome> Remaining(RunBudget? cap, RunBudget? specCap, string spendFile, string taskId)
    {
        if (cap is null && specCap is null)
        {
            return Result.Ok<RunBudget?, ExecutorOutcome>(null);
        }
        if ((cap?.MaxUsd ?? specCap?.MaxUsd) is not null && host.Pricer is null)
        {
            return new ExecutorOutcome(ExecutorEnd.Failed, "budget_unpriced") { Detail = "a USD cap needs a pricer" };
        }
        var read = SpendLog.Read(spendFile);
        if (!read.TryGetValue(out var spend))
        {
            return new ExecutorOutcome(ExecutorEnd.Failed, read.Error.Code) { Detail = read.Error.Detail };
        }
        var spent = spend.ForTask(taskId);
        var left = SpendCaps.Remaining(cap, specCap, spend, taskId)!;
        return left.MaxTokens <= 0 || left.MaxUsd <= 0
            ? new ExecutorOutcome(ExecutorEnd.BudgetExceeded, "budget") { Detail = $"the task already spent {spent.Usd} USD, {spent.InputTokens + spent.OutputTokens} tokens; the spec {spend.Spec.Usd} USD" }
            : left;
    }

    /// <summary>RPL-020 c: uncommitted changes or commits since base, outside <c>.kodemancer/</c>; a Git error counts as changed (LTP-010 d).</summary>
    private static bool HasDiff(ExecutorRequest request)
    {
        var opened = GitRepository.Open(request.Worktree.Path);
        if (!opened.TryGetValue(out var repo))
        {
            return true;
        }
        using (repo)
        {
            var status = GitStatus.Read(repo);
            if (!status.TryGetValue(out var changes) || !GitStatus.IsCleanExcept(changes, DeliveryPaths.FolderName))
            {
                return true;
            }
            var head = repo.Repo.Head.Tip?.Sha;
            return head is null || GitSquash.TreesEqualExceptState(repo, request.BaseSha, head) is not { IsSuccess: true, Value: true };
        }
    }
}
