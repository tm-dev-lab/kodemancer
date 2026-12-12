using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>
/// Decision Log "Unattended approvals": with no human to ask, the first approval request parks the task as Needs you
/// with the exact command. It stops the session first (the Stop seam, LTP-006), so the refusal is never counted as a
/// denial and the loop ends as cancelled; the session reads <see cref="Parked"/>.
/// </summary>
internal sealed class ParkingApprovalBroker(CancellationTokenSource stop) : IApprovalBroker
{
    public ApprovalRequest? Parked { get; private set; }

    public Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        Parked ??= request;
        stop.Cancel();
        return Task.FromResult(ApprovalOutcome.Denied("parked for the human"));
    }

    public ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision) => new(ResolveStatus.NotPending);

    public int StopExecution(string projectId, string executionId) => 0;

    public bool HasRunGrant(string projectId, string runId, string grantKey) => false;

    public void EndRun(string projectId, string runId)
    {
    }

    public IReadOnlyList<PendingApproval> Pending(string projectId) => [];
}

/// <summary>
/// M3-24 (1): in Autonomous mode no one answers. Commands run in Full auto (the composer forces the mode) and opaque doubts run
/// too (<see cref="PolicyCommandGate.RunOpaqueDoubts"/>, F-04), so what still reaches a broker is the irreversible or the outside:
/// the LTP-080/081 exclusions (push, publish, global installs, privilege), LTP-082 (protected paths, the root, a path not
/// placeable inside), targets computed at run time in wrapped code (F-07: <c>$HOME</c>, <c>~</c>, a bare <c>cd</c>), arguments
/// outside the project folder (LTP-054), git and search whitelist misses (LTP-056/057) and protected writes (M1-20). Nothing
/// confines writes at run time (the Job Object limits processes, memory and time; the folder boundary is a static check of
/// the command text), so these checks are the boundary. Each is denied at once, recorded (and handed to <paramref name="taken"/> so the
/// runner saves it at once, F-02), and the agent is told to go another way; the session goes on (no Needs-you stop). The denial
/// counts for LTP-018, so an agent that insists gets the note at three and its session ends at five, as in any mode.
/// </summary>
internal sealed class AutonomousApprovalBroker(Func<DateTimeOffset> clock, Action<AloneDecision>? taken = null) : IApprovalBroker
{
    public const string GoAnotherWay = "Autonomous mode: no one approves this, so it is denied. Do not retry it or work around it "
        + "(another shell, a script, an alias, a link); reach the goal another way inside the project folder, or report it in warnings.";

    private readonly List<AloneDecision> _decisions = [];

    public IReadOnlyList<AloneDecision> Decisions
    {
        get
        {
            lock (_decisions)
                return [.. _decisions];
        }
    }

    public Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var details = request.Reason is null ? new[] { request.CommandText } : [request.CommandText, request.Reason];
        lock (_decisions)
        {
            var decision = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, clock(), details);
            _decisions.Add(decision);
            taken?.Invoke(decision);
        }
        return Task.FromResult(ApprovalOutcome.Denied(GoAnotherWay) with { Code = AutonomyCodes.DangerousCommand });
    }

    public ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision) => new(ResolveStatus.NotPending);

    public int StopExecution(string projectId, string executionId) => 0;

    public bool HasRunGrant(string projectId, string runId, string grantKey) => false;

    public void EndRun(string projectId, string runId)
    {
    }

    public IReadOnlyList<PendingApproval> Pending(string projectId) => [];
}

/// <summary>
/// Appends one <see cref="SpendEntry"/> per model call as soon as it returns (Decision Log "State and Git"), so the
/// per-task cap survives a kill. A failed append is kept for the outcome; the call's response is still returned.
/// </summary>
/// <param name="appended">M3-03: told after each successful append (the live spend event).</param>
internal sealed class SpendingBackend(IModelBackend inner, string spendFile, Func<Usage, SpendEntry> entry, Action<SpendEntry>? appended = null)
    : IModelBackend
{
    public DeliveryError? Error { get; private set; }

    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var result = await inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.TryGetValue(out var response) && response.Usage is { } usage)
        {
            var line = entry(usage);
            if (SpendLog.Append(spendFile, line) is { IsSuccess: false } failed)
            {
                Error ??= failed.Error;
            }
            else
            {
                appended?.Invoke(line);
            }
        }
        return result;
    }
}
