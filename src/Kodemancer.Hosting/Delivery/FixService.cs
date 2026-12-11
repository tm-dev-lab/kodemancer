using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M3-33: plan and approve the fix of a feature the final check held (a goal not met), for the app. Planning is one
/// <see cref="FixPlannerSession"/> call on the planner's model (the Deep tier); approving is the runner's
/// <see cref="Core.Delivery.Runner.DeliveryRunner.ApproveFix"/> under the feature's run lock, which adds the fix's tasks to the
/// same feature. No console output; results, never exceptions for expected failures.
/// </summary>
public static class FixService
{
    /// <param name="maxUsd">The feature's spending limit (Settings' and the consent's, the smaller), or null: the planning
    /// spends at most what is left of it.</param>
    public static async Task<Result<PlannerOutcome, HostingError>> PlanAsync(HostContext host, string repo, FixPlanRequest request, Func<ModelCatalog> catalog,
        string? configPath, decimal? maxUsd, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            var root = main.WorkingDirectory ?? main.OpenedPath;
            if (ProjectSettingsStore.LostLimits(host, root) is { } lost) // M3-36 review F-01
                return lost;
            var loaded = ConfigFile.Load(host, configPath, root);
            if (!loaded.TryGetValue(out var file))
                return HostingError.Of(loaded.Error);
            var layout = WorktreeLayout.For(main, host.LocalDataRoot);
            var identity = GitIdentity.Resolve(main);
            if (!layout.TryGetValue(out var wt) || !identity.TryGetValue(out var who))
                return HostingError.Of($"git: {(layout.IsSuccess ? identity.Error.ToString() : layout.Error.ToString())}");
            var paths = new DeliveryPaths(root);
            var budget = Remaining(paths, request.SpecId, maxUsd);
            if (!budget.TryGetValue(out var left))
                return budget.Error;
            var binder = new ModelBinder(file.Config, catalog(), host, null);
            using var log = SessionLogs.For(paths, DeliveryIds.IsValid(request.SpecId) ? request.SpecId : "invalid", "fix-plan");
            var session = new FixPlannerSession(main, wt, who, t => DeliveryComposer.Bound(host, binder.Resolve(t)), new PlannerOptions
            {
                OnEvent = SessionLogs.LoopEvents(log),
                Budget = left,
            });
            var outcome = await session.RunAsync(request, ct).ConfigureAwait(false);
            log.Write("fix_plan_end", ("end", outcome.End.ToString()), ("code", outcome.Code), ("usd", outcome.Cost.Amount));
            return outcome;
        }
    }

    /// <summary>
    /// Approves the proposed fix: its tasks join the feature, which is reopened; the app's next run builds them. With
    /// <paramref name="shownDraft"/> (<see cref="FixDraft.Fingerprint"/>), a draft that changed since it was shown is refused.
    /// </summary>
    public static Result<FixRound, HostingError> Approve(HostContext host, string repo, string specId, string? shownDraft = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var built = DeliveryComposer.Build(new DeliverySettings(specId), host, main, paths, binder: null);
            if (!built.TryGetValue(out var runner))
                return HostingError.Of(built.Error);
            var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id.Name : "you";
            var approved = runner.ApproveFix(specId, who, shownDraft);
            return approved.TryGetValue(out var round) ? round : new HostingError(approved.Error.Code, approved.Error.Detail);
        }
    }

    /// <summary>
    /// What is left of the feature's limit, or null without one. With a limit, a spend log that cannot be read leaves what is
    /// left unknown: refused (<see cref="FixCodes.SpendUnknown"/>), never the whole limit.
    /// </summary>
    public static Result<RunBudget?, HostingError> Remaining(DeliveryPaths paths, string specId, decimal? maxUsd)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (maxUsd is not { } cap || !DeliveryIds.IsValid(specId))
            return Result.Ok<RunBudget?, HostingError>(null);
        var read = SpendLog.Read(paths.SpendFile(specId));
        if (!read.TryGetValue(out var s))
            return new HostingError(FixCodes.SpendUnknown, $"the spend log of `{specId}` cannot be read: {read.Error.Code}");
        return Result.Ok<RunBudget?, HostingError>(new RunBudget(MaxUsd: Math.Max(0m, cap - s.Spec.Usd)));
    }
}
