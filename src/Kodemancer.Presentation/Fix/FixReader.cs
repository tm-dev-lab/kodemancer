using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Fix;

/// <summary>
/// M3-33: what the fix conversation shows, read from the feature's spec folder, its state, its fix plan
/// (<c>state/&lt;spec&gt;.fixplan.json</c>) and its spend log. Codes and numbers only; the words are <see cref="FixText"/>'s.
/// </summary>
/// <param name="Hold">Why the feature is on hold; null once the fix is approved (the feature is reopened) or when it is not held.</param>
/// <param name="Plan">The planning of this fix round; null before the first call.</param>
/// <param name="DraftTasks">The proposed fix's tasks, parsed from the files the app wrote (empty without a proposal).</param>
/// <param name="SpentUsd">Everything spent on the feature (its tasks, its checks, the planning of this fix); null when unreadable.</param>
/// <param name="CapUsd">The feature's spending limit; null without one.</param>
public sealed record FixFacts(string SpecId, string Title, IReadOnlyList<GlobalCriterion> Goals, HoldFacts? Hold, FixPlanState? Plan,
    IReadOnlyList<TaskDocument> DraftTasks, decimal? SpentUsd, decimal? CapUsd, bool Autonomous)
{
    /// <summary>A proposal waits for the person's answer.</summary>
    public bool HasDraft => Plan is { Draft: not null, Approved: false } && Hold is not null;

    /// <summary>
    /// The fix of this round was approved and the feature is being built again: its tasks belong to the feature now. Once the
    /// feature is held again, the approved round is spent and a new one can be planned.
    /// </summary>
    public bool IsApproved => Hold is null && Plan is { Draft: not null };

    public decimal PlanningUsd => Plan?.Usd ?? 0m;

    /// <summary>A plain identity of what is drawn: a reload with the same one redraws nothing.</summary>
    public string Signature => string.Join('|', Hold is null, Plan?.Round, Plan?.Turns, Plan?.Changes.Count, Plan?.Approved, Plan?.Draft?.Title, SpentUsd, CapUsd, Autonomous);
}

public static class FixReader
{
    public static Result<FixFacts, PresentationError> Read(string root, string specId, decimal? settingsCap)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        if (!DeliveryIds.IsValid(specId))
            return new PresentationError(FinishCodes.FeatureUnreadable, $"invalid feature id '{specId}'");
        var paths = new DeliveryPaths(Path.GetFullPath(root));
        try
        {
            var folder = SpecFolder.Load(paths, specId);
            if (!folder.TryGetValue(out var f))
                return new PresentationError(FinishCodes.FeatureUnreadable, folder.Error.ToString());
            var loaded = new StateStore(paths).Load(specId);
            if (!loaded.TryGetValue(out var snapshot) || snapshot.State is not { } state)
                return new PresentationError(FinishCodes.FeatureUnreadable, loaded.IsSuccess ? $"feature '{specId}' has no delivery state" : loaded.Error.ToString());
            var plan = new FixPlanStore(paths, specId).Load();
            if (!plan.TryGetValue(out var p))
                return new PresentationError(plan.Error.Code, plan.Error.Detail);
            var held = state.Status == SpecStatus.Completed
                ? HoldFacts.Of(state.Handoff?.Code, state.Final, f.Spec.GlobalCriteria, state.Tasks.Count, state.Fixes.Count) : null;
            // This round's plan: the one waiting (round = approved fixes + 1), or the approved one while its feature is being
            // built (the round is in the state, the feature not held). Held again after it, that plan is spent: the next
            // planning starts round N + 1.
            var current = p switch
            {
                { Approved: false } when p.Round == state.Fixes.Count + 1 => p,
                not null when p.Round == state.Fixes.Count && held is null => p,
                _ => null,
            };
            var drafts = current?.Draft?.Tasks.Select(t => TaskDocument.Parse(t.Content)).Where(d => d.IsSuccess).Select(d => d.Value).ToList() ?? [];
            var spend = SpendLog.Read(paths.SpendFile(specId));
            var consent = AutonomyConsents.Covering(paths, specId);
            return new FixFacts(specId, f.Spec.Title, f.Spec.GlobalCriteria, held, current, drafts, spend.IsSuccess ? spend.Value.Spec.Usd : null,
                AutonomyConsents.EffectiveCap(settingsCap, consent), consent is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PresentationError(DeliveryCodes.IoError, ex.Message);
        }
    }
}
