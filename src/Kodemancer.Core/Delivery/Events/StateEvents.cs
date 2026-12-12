using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Delivery.Events;

/// <summary>
/// M3-03: the events one durable state write implies, from the state before and after it. Raising from the save itself
/// covers every writer that goes through it (runner, reconcile, unblock, setup-done, final-fix answers, integration) and
/// keeps "after the write" true by construction. Order per write: per task in state order, cleared wait, phase change,
/// attempt start, raised wait, integrated; then the final-fix wait; then the spec status.
/// </summary>
internal static class StateEvents
{
    /// <summary>Nothing for the first sight of a state (no earlier one to compare) or for a task it does not know yet.</summary>
    public static IReadOnlyList<DeliveryEvent> Diff(SpecState? before, SpecState after)
    {
        if (before is null)
            return [];
        var spec = after.SpecId;
        var events = new List<DeliveryEvent>();
        foreach (var t in after.Tasks)
        {
            if (before.Tasks.FirstOrDefault(o => o.TaskId == t.TaskId) is not { } old)
                continue;
            var (wasWaiting, isWaiting) = (Wait(old), Wait(t));
            var newWait = isWaiting is not null && (wasWaiting != isWaiting || t.NeedsYou.Count > old.NeedsYou.Count);
            if (wasWaiting is { } cleared && (newWait || isWaiting is null))
                events.Add(new NeedsYouCleared(spec, t.TaskId, cleared.Kind, cleared.Code));
            if (old.Status != t.Status || old.Phase != t.Phase)
                events.Add(new TaskPhaseChanged(spec, t.TaskId, t.Status, t.Phase));
            if (t.AttemptLog.Count > old.AttemptLog.Count && t.AttemptLog[^1] is { } a)
                events.Add(new AttemptStarted(spec, t.TaskId, a.Number, a.Tier, a.Model));
            if (newWait)
                events.Add(new NeedsYouRaised(spec, t.TaskId, isWaiting!.Kind, isWaiting.Code));
            if (t.Status == DeliveryTaskStatus.Done && old.Status != DeliveryTaskStatus.Done)
                events.Add(new Integrated(spec, t.TaskId, t.ReviewedSha));
        }
        var (fixBefore, fixAfter) = (ProposedFix(before), ProposedFix(after));
        if (fixBefore is not null && fixBefore != fixAfter)
            events.Add(new NeedsYouCleared(spec, fixBefore, null, Runner.RunnerCodes.FinalFixProposed));
        if (fixAfter is not null && fixBefore != fixAfter)
            events.Add(new NeedsYouRaised(spec, fixAfter, null, Runner.RunnerCodes.FinalFixProposed));
        if (before.Status != after.Status)
            events.Add(new SpecStatusChanged(spec, after.Status));
        if (Ending(before, after) is { } ending)
            events.Add(new FeatureEnded(spec, ending));
        return events;
    }

    /// <summary>
    /// M3-22h: the feature's ending this write made: a new hand-off (delivered, held, or waiting for the person), else a fix
    /// newly proposed by the final check (the first gap). The same hand-off or fix saved again is no new ending.
    /// </summary>
    internal static FeatureEnding? Ending(SpecState before, SpecState after)
    {
        if (after.Handoff is { } handoff && !SameHandoff(before.Handoff, handoff))
            return handoff.IsDelivered ? FeatureEnding.Delivered : handoff.IsHeld ? FeatureEnding.Held : FeatureEnding.WaitsForYou;
        if (after.Final is { Status: FinalVerificationStatus.FixProposed or FinalVerificationStatus.FixConfirmed, Fix: { } fix }
            && before.Final?.Fix?.Id != fix.Id)
            return FeatureEnding.FixStarted;
        return null;
    }

    private static bool SameHandoff(HandoffState? before, HandoffState after) =>
        before is not null && before.Code == after.Code && before.At == after.At;

    private sealed record Waiting(NeedsYouKind? Kind, string Code);

    /// <summary>What a task waits for: its last NEEDS_YOU record (Park stores "&lt;code&gt;: &lt;detail&gt;") or its block code.</summary>
    private static Waiting? Wait(TaskState t) => t.Status switch
    {
        DeliveryTaskStatus.NeedsYou when t.NeedsYou is [.., var last] => new(last.Kind, CodeOf(last.Detail)),
        DeliveryTaskStatus.NeedsYou => new(null, "needs_you"),
        DeliveryTaskStatus.Blocked => new(null, t.Block?.Code ?? "blocked"),
        _ => null,
    };

    private static string CodeOf(string detail)
    {
        var i = detail.IndexOf(": ", StringComparison.Ordinal);
        return i > 0 ? detail[..i] : "needs_you";
    }

    private static string? ProposedFix(SpecState s) =>
        s.Final is { Status: FinalVerificationStatus.FixProposed, Fix: { } fix } ? fix.Id : null;
}
