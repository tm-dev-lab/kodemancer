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
