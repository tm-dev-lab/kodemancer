using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Fix;

/// <summary>One call to the fix planner: plan (or go on), or a change to the proposed fix ("Ask for changes").</summary>
public sealed record FixCall(string Root, string SpecId)
{
    public string? Change { get; init; }

    /// <summary>The feature's spending limit; the planning spends at most what is left of it.</summary>
    public decimal? CapUsd { get; init; }
}

/// <summary>
/// M3-33: the fix conversation's seam. The real one is <see cref="HostedFixPlanner"/> (Hosting's <see cref="FixService"/>); tests use
/// the fake model backend behind it or a fake, and the UI scenes a <see cref="ScriptedFixPlanner"/>, so nothing calls a real model.
/// </summary>
public interface IFixPlanner
{
    Task<PlanCallResult> PlanAsync(FixCall request, CancellationToken ct);

    /// <summary>Approves the proposed fix: its tasks join the held feature, which is reopened (<c>DeliveryRunner.ApproveFix</c>).</summary>
    /// <param name="shownDraft">The fingerprint of the draft the person saw (<c>FixDraft.Fingerprint</c>); a changed draft is refused.</param>
    Task<ApproveOutcome> ApproveAsync(string root, string specId, string? shownDraft);
}

/// <summary>The real fix planner, each call on a background task; every failure is a result (an unexpected one is <c>internal_error</c>).</summary>
public sealed class HostedFixPlanner(HostContext host, string? configPath = null, Func<Core.Catalog.ModelCatalog>? catalog = null) : IFixPlanner
{
    private readonly Func<Core.Catalog.ModelCatalog> _catalog = catalog ?? (() => CatalogService.For(host).Current);

    public async Task<PlanCallResult> PlanAsync(FixCall request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var call = request;
        try
        {
            var ran = await Task.Run(() => FixService.PlanAsync(host, call.Root, new FixPlanRequest(call.SpecId, call.Change), _catalog, configPath, call.CapUsd, ct), ct)
                .ConfigureAwait(false);
            return ran.TryGetValue(out var outcome)
                ? new PlanCallResult(outcome.End, outcome.Code, outcome.Detail)
                : new PlanCallResult(PlannerEnd.Failed, ran.Error.Binding is not null ? PlannerCodes.PlannerUnavailable : ran.Error.Code, ran.Error.Message);
        }
        catch (OperationCanceledException)
        {
            return new PlanCallResult(PlannerEnd.Cancelled, PlannerCodes.PlannerStopped, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PlanCallResult(PlannerEnd.Failed, Core.Delivery.DeliveryCodes.IoError, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = PlannerCallCodes.Internal(ex);
            return new PlanCallResult(PlannerEnd.Failed, error.Code, error.Detail);
        }
    }

    public async Task<ApproveOutcome> ApproveAsync(string root, string specId, string? shownDraft)
    {
        try
        {
            var approved = await Task.Run(() => FixService.Approve(host, root, specId, shownDraft)).ConfigureAwait(false);
            return new ApproveOutcome(approved.IsSuccess ? null : new PresentationError(approved.Error.Code, approved.Error.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ApproveOutcome(new PresentationError(Core.Delivery.DeliveryCodes.IoError, ex.Message));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ApproveOutcome(PlannerCallCodes.Internal(ex));
        }
    }
}

/// <summary>
/// The UI scenes' fix planner (launch option <c>--planner</c>, as <see cref="ScriptedPlanner"/>): <c>hold</c> never returns until
/// stopped, <c>busy</c> fails as a busy AI service does. A scene's proposal is a fixture file, read without calling this. With
/// <paramref name="approvals"/>, Approve fix is the real <see cref="FixService.Approve"/>, which calls no model.
/// </summary>
public sealed class ScriptedFixPlanner(string script, HostContext? approvals = null) : IFixPlanner
{
    public async Task<PlanCallResult> PlanAsync(FixCall request, CancellationToken ct)
    {
        if (script != ScriptedPlanner.Hold)
            return new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerStopped, "provider answered 429 rate_limited (scripted)");
        try
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopped: the call ends as the real one does
        }
        return new PlanCallResult(PlannerEnd.Cancelled, PlannerCodes.PlannerStopped, null);
    }

    public Task<ApproveOutcome> ApproveAsync(string root, string specId, string? shownDraft) => approvals is not null && script == ScriptedPlanner.Hold
        ? new HostedFixPlanner(approvals).ApproveAsync(root, specId, shownDraft)
        : Task.FromResult(new ApproveOutcome(new PresentationError(PlannerCodes.PlannerUnavailable, "scripted fix planner: approval is not scripted")));
}

/// <summary>No fix planner wired: every call ends as "no AI service is ready to plan".</summary>
public sealed class NoFixPlanner : IFixPlanner
{
    public static readonly NoFixPlanner Instance = new();

    public Task<PlanCallResult> PlanAsync(FixCall request, CancellationToken ct) =>
        Task.FromResult(new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerUnavailable, "no fix planner is wired in this app"));

    public Task<ApproveOutcome> ApproveAsync(string root, string specId, string? shownDraft) =>
        Task.FromResult(new ApproveOutcome(new PresentationError(PlannerCodes.PlannerUnavailable, "no fix planner is wired in this app")));
}
