using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting.Processes;
using Kodemancer.PowerShell;

namespace Kodemancer.Hosting.Delivery;

/// <summary>What a delivery run is asked for (the CLI's flags, the app's choices).</summary>
public sealed record DeliverySettings(string SpecId)
{
    public AutonomyMode? Autonomy { get; init; }

    /// <summary>The command mode in force for the executors (null: the project's settings).</summary>
    public PermissionMode? Mode { get; init; }

    public decimal? MaxUsd { get; init; }

    /// <summary>M3-15: the cap per task (Settings' "For each task"); null is no limit (owner: none by default).</summary>
    public decimal? TaskMaxUsd { get; init; }

    /// <summary>M2-18, off by default (O5 until M2-21).</summary>
    public bool FinalVerification { get; init; }

    /// <summary>M3-38: the app asks for a Git name and email before the hand-off (<see cref="RunnerOptions.IdentityMissing"/>); the CLI does not.</summary>
    public bool AskForIdentity { get; init; }

    /// <summary>M3-38 review F-06: the runner that reads the name and email (the app's own; tests a fake); null: the system's git.</summary>
    public IProcessRunner? IdentityGit { get; init; }
}

/// <summary>
/// M3-07: the live listeners of an in-process run (the app's <c>ProjectSession</c>); the CLI passes none. Without
/// <see cref="Human"/> an executor's first approval request parks the task as Needs you (Decision Log "Unattended approvals").
/// </summary>
public sealed record DeliveryListeners
{
    /// <summary>M3-03: task phase, proof, review, spend and the rest; none by default.</summary>
    public IDeliveryEvents? Events { get; init; }

    /// <summary>The human who answers command approvals while the run waits (the app's broker).</summary>
    public IApprovalBroker? Human { get; init; }

    /// <summary>Where the executors' permission events go (requested, resolved, auto-approved...).</summary>
    public IPermissionEventSink? Permissions { get; init; }
}

/// <summary>
/// M2-13 (moved by M3-02): a thin composition of the Core runner (M2-11/12), the executor, proof, reviewer and
/// integration services, bound to models exactly as <c>run</c> binds them.
/// </summary>
public static class DeliveryComposer
{
    /// <summary>The one place <see cref="RunnerOptions"/> is built.</summary>
    /// <param name="events">M3-03: the live listener (the app); none by default.</param>
    public static RunnerOptions Options(DeliverySettings settings, HostContext host, IDeliveryEvents? events = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        return new()
        {
            Mode = settings.Autonomy ?? AutonomyMode.Guided,
            FinalVerification = settings.FinalVerification,
            SpecBudget = settings.MaxUsd is { } usd ? new RunBudget(MaxUsd: usd) : null,
            TaskBudget = settings.TaskMaxUsd is { } task ? new RunBudget(MaxUsd: task) : null,
            // M2-15: after a host-setup wait, commands see what the setup installed (the registry on Windows; tests fake it).
            RefreshHostEnvironment = () => HostSetupResume.ApplyToProcess(host.HostEnvironment),
            CrashPoint = host.CrashPoint,
            Events = events ?? NoDeliveryEvents.Instance,
        };
    }

    /// <param name="binder">Null for <c>unblock</c>/<c>accept</c>: they never reach a model.</param>
    /// <param name="listeners">M3-07: the app's live listeners and approval broker; null for the CLI.</param>
    public static Result<DeliveryRunner, string> Build(DeliverySettings settings, HostContext host, GitRepository main, DeliveryPaths paths, ModelBinder? binder,
        DeliveryListeners? listeners = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(main);
        var layout = WorktreeLayout.For(main, host.LocalDataRoot);
        var identity = GitIdentity.Resolve(main);
        if (!layout.TryGetValue(out var wt) || !identity.TryGetValue(out var who))
            return Result.Fail<DeliveryRunner, string>($"git: {(layout.IsSuccess ? identity.Error.ToString() : layout.Error.ToString())}");
        // The same proof settings as setup-done (M2-15): the project's denied patterns narrow what may run.
        var proof = new ProofRunner(host.CommandRunner(), new ProofOptions { Policy = ProjectPolicy.StoreFor(host, main.WorkingDirectory ?? main.OpenedPath).Load().Policy });
        // DLV-068: the base proof of an integration is never cancelled mid-way.
        var integration = new IntegrationService(main, wt, new StateStore(paths), who, (p, w, sha) => proof.RunAsync(p, w, sha, false, CancellationToken.None),
            new IntegrationOptions { CrashPoint = host.CrashPoint });
        var resolve = (Tier t) => Bound(host, binder!.Resolve(t));
        var logs = new TaskLogs(paths); // M3-22b: one log per task per run, shared by the runner and the task's sessions
        var autonomous = settings.Autonomy == AutonomyMode.Autonomous;
        var executor = new LoggedExecutor(tier => !resolve(TierPolicy.ModelTier(tier)).TryGetValue(out var m) ? null : new ExecutorHost
        {
            Backend = m.Backend,
            Model = m.Model,
            Effort = m.Effort, // M3-22d: recorded per attempt for the tries line
            ModelName = m.Entry?.Name,
            Connection = m.ConnectionId,
            Pricer = m.Pricing is { } price ? price.Price : null,
            // M3-24 (1): Autonomous implies Full auto; what Full auto still asks about is denied alone in the session.
            PolicyFor = r => new ModeOverrideStore(ProjectPolicy.StoreFor(host, r), autonomous ? PermissionMode.FullAuto : settings.Mode),
            Shell = ShellParser.Instance,
            Human = listeners?.Human,
            Events = listeners?.Permissions ?? new RecordingEventSink(),
            Identity = who,
            Configure = o => m.Apply(o).TryGetValue(out var applied) ? applied : o,
        }, logs);
        var reviewer = new LoggedReviewer(t => Bound(host, binder!.Resolver.ResolveReviewer(t)), logs, settings.SpecId);
        // M3-24 F-05: the one Pause stops any run, the CLI's too, at its next safe point.
        var options = Options(settings, host, listeners?.Events) with { Paused = () => ProjectPause.IsPaused(paths), TaskLog = logs };
        // M3-24 review F-03/F-05: the consent the run started under, withdrawn, accepted again or unreadable, stops it at the next
        // safe point. M3-15: it must still be the one covering this feature, so a lane switched to Guided under a project consent
        // stops the run too (FollowConsent and the lane read the same covering consent).
        if (autonomous && AutonomyConsents.Covering(paths, settings.SpecId) is { } started)
            options = options with { AutonomyWithdrawn = () => AutonomyConsents.Covering(paths, settings.SpecId) != started };
        if (settings.AskForIdentity) // M3-38: the app's runs and checks wait for a name and email (read as the form writes them)
        {
            var folder = main.WorkingDirectory ?? main.OpenedPath;
            var git = settings.IdentityGit ?? new SystemProcessRunner();
            options = options with
            {
                IdentityMissing = () => GitIdentityWriter.IsMissingAsync(git, folder).GetAwaiter().GetResult(),
            };
        }
        if (binder is not null) // M3-39: Join both asks the model of the feature's normal tasks only where a plain merge conflicts
            options = options with { Joiner = new ModelSameFileJoiner(() => resolve(TierPolicy.ModelTier(TaskTier.Normal)), host.Time.GetUtcNow) };
        if (autonomous && binder is not null) // M3-24 (3): the planner's model rewrites a stuck task once
            options = options with { Rewriter = new ModelTaskRewriter(() => resolve(ModelConfig.DefaultTier(AgentFunction.Plan))) };
        return new DeliveryRunner(main, wt, who, executor, proof, reviewer, integration, options);
    }

    /// <summary>
    /// Every executor tier the escalation ladder can reach (the planned tier up to complex, by rejection or by
    /// <c>retry_higher_tier</c>) and its reviewer must bind before the run starts; the first that does not is returned.
    /// </summary>
    public static BindingError? Unbound(ModelBinder binder, IReadOnlyList<TaskDocument> tasks)
    {
        ArgumentNullException.ThrowIfNull(binder);
        ArgumentNullException.ThrowIfNull(tasks);
        if (tasks.Count == 0)
            return null;
        for (var t = tasks.Min(x => x.Tier); t <= TaskTier.Complex; t++)
        {
            var tier = TierPolicy.ModelTier(t);
            var problem = binder.Resolve(tier) is { IsSuccess: false } e ? e.Error
                : binder.Resolver.ResolveReviewer(tier) is { IsSuccess: false } r ? r.Error : null;
            if (problem is not null)
                return problem;
        }
        return null;
    }

    /// <summary>
    /// M3-24 review F-06: the first model a run of <paramref name="tasks"/> may call that the catalog has no prices for, or null:
    /// the executor and reviewer of every tier from the lowest planned one up (as <see cref="Unbound"/>), and the planner that
    /// rewrites a stuck task. A spending limit cannot be measured without prices.
    /// </summary>
    public static string? Unpriced(ModelBinder binder, IReadOnlyList<TaskDocument> tasks)
    {
        ArgumentNullException.ThrowIfNull(binder);
        ArgumentNullException.ThrowIfNull(tasks);
        var models = new List<Result<ResolvedModel, BindingError>> { binder.Resolve(ModelConfig.DefaultTier(AgentFunction.Plan)) };
        for (var t = tasks.Count == 0 ? TaskTier.Complex + 1 : tasks.Min(x => x.Tier); t <= TaskTier.Complex; t++)
            models.AddRange([binder.Resolve(TierPolicy.ModelTier(t)), binder.Resolver.ResolveReviewer(TierPolicy.ModelTier(t))]);
        return models.Where(m => m.IsSuccess).Select(m => m.Value).FirstOrDefault(m => m.Pricing is null)?.Model;
    }

    /// <summary>The resolved model, with its backend replaced when the host says so (tests).</summary>
    public static Result<ResolvedModel, BindingError> Bound(HostContext host, Result<ResolvedModel, BindingError> r)
    {
        ArgumentNullException.ThrowIfNull(host);
        return r.TryGetValue(out var m) && host.BackendOverride is { } fake ? m with { Backend = fake(m) } : r;
    }
}

/// <summary>
/// The executor's session lines go to the task's log of this run (M3-22b: shared with the runner's setup, proof and stop lines,
/// <see cref="TaskLogs"/>), under <c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;/</c> (git-ignored). A tier that stopped binding after
/// the up-front check (a key removed mid-run) ends the session as a coded failure, never an exception.
/// </summary>
internal sealed class LoggedExecutor(Func<TaskTier, ExecutorHost?> hostFor, TaskLogs logs) : ITaskExecutor
{
    public const string TierUnbound = "tier_unbound";

    public string ModelFor(TaskTier tier) => hostFor(tier)?.Model ?? TierUnbound;

    public Effort? EffortFor(TaskTier tier) => hostFor(tier)?.Effort;

    public string? ModelNameFor(TaskTier tier) => hostFor(tier)?.ModelName;

    /// <summary>M3-22j: the effort as the log writes it (<c>low</c>, <c>medium</c>, <c>high</c>).</summary>
    internal static string EffortCode(Effort effort) => effort switch
    {
        Effort.Low => "low",
        Effort.Medium => "medium",
        _ => "high",
    };

    public async Task<ExecutorOutcome> RunAsync(ExecutorRequest request, TaskTier tier, CancellationToken ct)
    {
        if (hostFor(tier) is not { } host)
            return new ExecutorOutcome(ExecutorEnd.Failed, TierUnbound) { Detail = $"no model is bound for the {tier} tier; check the config" };
        var log = logs.For(request.SpecId, request.Brief.Task.Id);
        var onEvent = SessionLogs.LoopEvents(log);
        // M3-22j: the effort and the skills the session runs with, beside the model.
        log.Write("session_start", ("role", "executor"), ("task", request.Brief.Task.Id), ("model", host.Model), ("tier", tier.ToString()),
            ("model_name", host.ModelName), ("effort", host.Effort is { } effort ? EffortCode(effort) : null),
            ("skills", request.Brief.Skills.Select(s => s.Name).ToList()));
        var outcome = await new ExecutorSession(host with
            {
                Configure = o => (host.Configure?.Invoke(o) ?? o) with { OnEvent = onEvent },
                Events = new LoggedPermissionSink(host.Events, log),
            })
            .RunAsync(request, ct).ConfigureAwait(false);
        log.Write("session_end", ("role", "executor"), ("end", outcome.End.ToString()), ("code", outcome.Code), ("detail", outcome.Detail is { } detail ? LogTail.Of(detail) : null),
            ("summary", outcome.Result?.Summary is { } summary ? LogTail.Of(summary) : null), ("question", outcome.Result?.Question?.Text));
        return outcome;
    }
}

/// <summary>The reviewer's session lines, in the same task log as the executor's (M3-22b).</summary>
internal sealed class LoggedReviewer(Func<Tier, Result<ResolvedModel, BindingError>> resolve, TaskLogs logs, string specId) : ITaskReviewer
{
    public string? ModelFor(Tier executorTier) => Bound(executorTier)?.Model;

    public Effort? EffortFor(Tier executorTier) => Bound(executorTier)?.Effort;

    public string? ModelNameFor(Tier executorTier) => Bound(executorTier)?.Entry?.Name;

    public async Task<ReviewSessionResult> RunAsync(ReviewRequest request, CancellationToken ct)
    {
        var log = logs.For(specId, request.Task.Id);
        var bound = Bound(request.ExecutorTier);
        // M3-22j: the reviewer's model, effort and skills at its start (the session resolves the same binding).
        log.Write("session_start", ("role", "reviewer"), ("task", request.Task.Id), ("model", bound?.Model), ("model_name", bound?.Entry?.Name),
            ("effort", bound?.Effort is { } effort ? LoggedExecutor.EffortCode(effort) : null), ("skills", request.Skills.Select(s => s.Name).ToList()));
        var result = await new ReviewerSession(resolve, new ReviewSessionOptions { OnEvent = SessionLogs.LoopEvents(log) }).RunAsync(request, ct).ConfigureAwait(false);
        log.Write("session_end", ("role", "reviewer"), ("status", result.Status.ToString()), ("model", result.ReviewerModel),
            ("errors", result.Errors.Select(e => e.Code).ToList()));
        return result;
    }

    private ResolvedModel? Bound(Tier executorTier) => resolve(executorTier).TryGetValue(out var m) ? m : null;
}
