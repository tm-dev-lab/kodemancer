using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// One call the Conversation makes to the planner: a new request (a feature just started), the answers with their notes,
/// a change to the written plan ("Ask for changes"), or nothing (go on: after a stop, or "Ask the AI to fix these").
/// </summary>
public sealed record PlanCall(string Root, string SpecId)
{
    public string? Request { get; init; }

    public IReadOnlyList<PlanAnswer>? Answers { get; init; }

    public string? Change { get; init; }
}

/// <summary>How a call ended: the planner's end and code (codes only; the plan itself is read back from disk).</summary>
public sealed record PlanCallResult(PlannerEnd End, string Code, string? Detail);

/// <summary>How an approval ended: null error when the plan was approved (committed on its branch, M2-05).</summary>
public sealed record ApproveOutcome(PresentationError? Error);

/// <summary>The Conversation's own code for an exception nobody expected (a bug), as the CLI's catch-all reports it.</summary>
public static class PlannerCallCodes
{
    /// <summary>
    /// An unexpected exception in a planner or approval call. The detail is the exception's type and its redacted message,
    /// the shape the CLI prints as "internal error" (exit code 1, <c>CliApp</c>'s catch-all); the page recovers.
    /// </summary>
    public const string InternalError = "internal_error";

    /// <summary>The coded error of <paramref name="exception"/>: its type and message, secrets redacted.</summary>
    public static PresentationError Internal(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return new PresentationError(InternalError, exception.GetType().Name + ": " + Core.Permissions.SecretRedactor.Redact(exception.Message));
    }
}

/// <summary>
/// M3-14's question seam: the planner (M2-16) in-process. The real one is <see cref="HostedPlanner"/>; tests use the fake
/// model backend behind it, and the UI scenes a <see cref="ScriptedPlanner"/>, so nothing calls a real model.
/// </summary>
public interface IPlanner
{
    Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct);

    /// <summary>Approves the plan on disk; the M2-05 checks run again first (a task file changed by hand is checked too).</summary>
    Task<ApproveOutcome> ApproveAsync(string root, string specId);
}

/// <summary>
/// The real planner: Hosting's <see cref="PlanService"/> (the CLI's <c>plan</c>) and <see cref="ApprovalService"/>, each on a
/// background task. Keys come from Windows Credential Manager through <see cref="HostContext"/>; the catalog is
/// <paramref name="catalog"/> (M3-28: the app's live catalog, the one its runs read), else the local copy (M3-27), never
/// fetched here. Every failure is a result, never an exception: an unexpected one is <see cref="PlannerCallCodes.InternalError"/>.
/// </summary>
public sealed class HostedPlanner(HostContext host, string? configPath = null, Func<Core.Catalog.ModelCatalog>? catalog = null) : IPlanner
{
    private readonly Func<Core.Catalog.ModelCatalog> _catalog = catalog ?? (() => CatalogService.For(host).Current);

    public async Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = new PlanRequest(request.Root, request.SpecId)
        {
            Task = request.Request,
            TypedAnswers = request.Answers,
            Change = request.Change,
            ConfigPath = configPath,
        };
        try
        {
            var ran = await Task.Run(() => PlanService.RunAsync(host, plan, _catalog, null, ct), ct)
                .ConfigureAwait(false);
            return ran.TryGetValue(out var result)
                ? new PlanCallResult(result.Outcome.End, result.Outcome.Code, result.Outcome.Detail)
                : new PlanCallResult(PlannerEnd.Failed, Code(ran.Error), ran.Error.Message);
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

    public async Task<ApproveOutcome> ApproveAsync(string root, string specId)
    {
        try
        {
            var approved = await Task.Run(() => ApprovalService.Approve(host, root, specId)).ConfigureAwait(false);
            return new ApproveOutcome(approved.Error is { } e ? new PresentationError(Code(e), e.Message) : null);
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

    /// <summary>A binding error keeps its own code (no AI service for planning); the rest is Hosting's.</summary>
    private static string Code(HostingError e) => e.Binding is not null ? PlannerCodes.PlannerUnavailable : e.Code;
}

/// <summary>
/// The UI scenes' planner (launch option <c>--planner</c>): <c>hold</c> never returns until stopped (the thinking state),
/// <c>busy</c> fails at once as a busy AI service does. It never reads a key or calls a model. With <paramref name="approvals"/>
/// (M3-28: the scene where approving starts the build), Approve plan is the real <see cref="ApprovalService"/>, which commits the
/// plan on its branch and calls no model.
/// </summary>
public sealed class ScriptedPlanner(string script, HostContext? approvals = null) : IPlanner
{
    public const string Hold = "hold";
    public const string Busy = "busy";

    public static bool IsKnown(string? script) => script is Hold or Busy;

    public async Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct)
    {
        if (script != Hold)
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

    public Task<ApproveOutcome> ApproveAsync(string root, string specId) => approvals is not null && script == Hold
        ? new HostedPlanner(approvals).ApproveAsync(root, specId)
        : Task.FromResult(new ApproveOutcome(new PresentationError(PlannerCodes.PlannerUnavailable, "scripted planner: approval is not scripted")));
}

/// <summary>No planner wired: every call ends as "no AI service is ready to plan", without reading a key or a file.</summary>
public sealed class NoPlanner : IPlanner
{
    public static readonly NoPlanner Instance = new();

    public Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct) =>
        Task.FromResult(new PlanCallResult(PlannerEnd.Failed, PlannerCodes.PlannerUnavailable, "no planner is wired in this app"));

    public Task<ApproveOutcome> ApproveAsync(string root, string specId) =>
        Task.FromResult(new ApproveOutcome(new PresentationError(PlannerCodes.PlannerUnavailable, "no planner is wired in this app")));
}
