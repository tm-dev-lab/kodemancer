using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>The task run's budget checks, spend records and proof progress (split from <c>TaskRun.cs</c> by size).</summary>
internal sealed partial class TaskRun
{
    /// <summary>
    /// BLUEPRINT §4.1: a task or spec cap reached parks the task (Budget), never an attempt. Otherwise
    /// <paramref name="remaining"/> is the smaller remainder of both caps (null without caps), for the next session.
    /// </summary>
    private RunReport? OverBudget(DTS resume, out RunBudget? remaining)
    {
        remaining = null;
        if (_o.TaskBudget is null && _o.SpecBudget is null)
            return null;
        var read = SpendLog.Read(parts.Paths.SpendFile(state.SpecId));
        if (!read.TryGetValue(out var spend))
            return Stop(read.Error.Code, read.Error.Detail);
        remaining = SpendCaps.Remaining(_o.TaskBudget, _o.SpecBudget, spend, _doc.Id);
        var code = SpendCaps.Reached(_o.TaskBudget, spend.ForTask(_doc.Id)) ? RunnerCodes.TaskBudget
            : SpendCaps.Reached(_o.SpecBudget, spend.Spec) ? RunnerCodes.SpecBudget : null;
        return code is null ? null : Park(NeedsYouKind.Budget, code, $"spent {spend.Spec.Usd} USD on the spec, {spend.ForTask(_doc.Id).Usd} on the task", resume);
    }

    /// <summary>Which cap stopped a session: the spec's when it tightened the task's remainder (or there is no task cap).</summary>
    private string BindingCap()
    {
        if (_o.SpecBudget is null || !SpendLog.Read(parts.Paths.SpendFile(state.SpecId)).TryGetValue(out var spend))
            return _o.SpecBudget is null ? RunnerCodes.TaskBudget : RunnerCodes.SpecBudget;
        return SpendCaps.Remaining(_o.TaskBudget, _o.SpecBudget, spend, _doc.Id) != SpendCaps.Remaining(_o.TaskBudget, null, spend, _doc.Id)
            ? RunnerCodes.SpecBudget : RunnerCodes.TaskBudget;
    }

    /// <summary>The reviewer's calls count against the caps too (the session itself does not append them).</summary>
    private void RecordSpend(ReviewSessionResult review)
    {
        if (review.ReviewerModel is null)
            return;
        var entry = new SpendEntry(_o.Clock(), state.SpecId, _doc.Id, "reviewer", "", review.ReviewerModel, review.Usage.PromptTokens,
            review.Usage.CompletionTokens, review.Cost.Amount);
        if (SpendLog.Append(parts.Paths.SpendFile(state.SpecId), entry) is { IsSuccess: false } failed)
            warnings.Add(new DeliveryWarning(failed.Error.Code, "reviewer spend not recorded: " + failed.Error.Detail));
        else
            parts.Events.Publish(SpendAppended.From(entry));
    }

    /// <summary>M3-03: proof entry progress as events (the task's, or the final verification's with no task id).</summary>
    internal static Action<ProofEntryProgress> ProgressTo(IDeliveryEvents events, string specId, string? taskId) => p =>
        events.Publish(p.Outcome is null
            ? new ProofEntryStarted(specId, taskId, p.Index, p.Rerun)
            : new ProofEntryFinished(specId, taskId, p.Index, p.Rerun, p.Outcome, p.ExitCode));

    private Action<ProofEntryProgress> ProofProgress(string taskId) => ProgressTo(parts.Events, state.SpecId, taskId);
}
