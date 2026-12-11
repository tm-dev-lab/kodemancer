using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>What <c>plan</c> is asked: the request text, the answers (<c>question=option</c>) or <c>--decide</c>, and the options.</summary>
public sealed record PlanRequest(string Repo, string SpecId)
{
    public string? Task { get; init; }

    public IReadOnlyList<string> Answers { get; init; } = [];

    /// <summary>M3-14: the app's answers as data, each with its optional note; used instead of <see cref="Answers"/> when set.</summary>
    public IReadOnlyList<PlanAnswer>? TypedAnswers { get; init; }

    /// <summary>M3-14 "Ask for changes": a change to the written plan (<see cref="PlannerRequest.Change"/>).</summary>
    public string? Change { get; init; }

    public bool Decide { get; init; }

    /// <summary>M3-25 <c>--restart</c>: discard this spec's pending planning first (never an approved spec).</summary>
    public bool Restart { get; init; }

    /// <summary>M2-17: one advisory review pass, off by default.</summary>
    public bool PlanReview { get; init; }

    public AutonomyMode? Autonomy { get; init; }

    public decimal? MaxUsd { get; init; }

    public string? ConfigPath { get; init; }
}

/// <summary>
/// What <c>plan</c> did: the planner's outcome and, when it planned, the spec folder (else null), the Autonomous approval decision
/// (null when not Autonomous or the folder cannot be read) and the self-approval (null unless it self-approved).
/// </summary>
public sealed record PlanResult(PlannerOutcome Outcome, string? SpecDir, PlanApprovalDecision? Decision, ApproveResult? SelfApproved);

/// <summary>
/// M2-13 <c>plan</c> (moved by M3-02): one <see cref="PlannerSession"/> call (M2-16). Questions come back for the next
/// call to answer or <c>Decide</c> (RPL-033). Autonomous mode self-approves when M2-05 allows. No console output: loop
/// events go to the session log and to <paramref name="onEvent"/>.
/// </summary>
public static class PlanService
{
    /// <summary>M3-25: the repository has no commit yet, so there is no code to plan against.</summary>
    public const string NoCommits = Core.Git.GitHealthCodes.NoCommits;

    public static async Task<Result<PlanResult, HostingError>> RunAsync(HostContext host, PlanRequest request, Func<ModelCatalog> catalog,
        Action<LoopEvent>? onEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);
        var opened = DeliveryRepo.Open(host, request.Repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            if (main.IsHeadUnborn().TryGetValue(out var unborn) && unborn)
                return new HostingError(NoCommits, "This repository has no commits yet. Commit your code first, then plan.");
            var repo = main.WorkingDirectory ?? main.OpenedPath;
            if (ProjectSettingsStore.LostLimits(host, repo) is { } lost) // M3-36 review F-01
                return lost;
            var loaded = ConfigFile.Load(host, request.ConfigPath, repo);
            if (!loaded.TryGetValue(out var file))
                return HostingError.Of(loaded.Error);
            var answers = new List<PlanAnswer>(request.TypedAnswers ?? []);
            foreach (var a in request.Answers)
            {
                var parts = a.Split('=', 2);
                if (parts.Length != 2)
                    return HostingError.Of($"--answer must be <question>=<option>, got `{a}`");
                answers.Add(new PlanAnswer(parts[0].Trim(), parts[1].Trim()));
            }
            var binder = new ModelBinder(file.Config, catalog(), host, null);
            var spec = request.SpecId;
            using var log = SessionLogs.For(new DeliveryPaths(repo), DeliveryIds.IsValid(spec) ? spec : "invalid", "plan");
            var logged = SessionLogs.LoopEvents(log);
            Func<Tier, Result<ResolvedModel, BindingError>> resolve = t => DeliveryComposer.Bound(host, binder.Resolve(t));
            var session = new PlannerSession(resolve, new PlannerOptions
            {
                OnEvent = e => { logged(e); onEvent?.Invoke(e); },
                Budget = request.MaxUsd is { } usd ? new RunBudget(MaxUsd: usd) : null,
                PlanReview = request.PlanReview ? new PlanReviewer(t => DeliveryComposer.Bound(host, binder.Resolver.ResolveReviewer(t))) : null,
            });
            var outcome = await session.RunAsync(new PlannerRequest(repo, spec, request.Task ?? "", answers.Count > 0 ? answers : null, request.Decide,
                request.Restart, request.Change), ct)
                .ConfigureAwait(false);
            log.Write("plan_end", ("end", outcome.End.ToString()), ("code", outcome.Code), ("usd", outcome.Cost.Amount));
            var paths = new DeliveryPaths(repo);
            if (outcome.End != PlannerEnd.Planned)
                return new PlanResult(outcome, null, null, null);
            if (request.Autonomy != AutonomyMode.Autonomous || !SpecFolder.Load(paths, spec).TryGetValue(out var folder))
                return new PlanResult(outcome, paths.SpecDir(spec), null, null);
            var decision = PlanApproval.Decide(AutonomyMode.Autonomous, outcome.Report!, folder.Tasks, ProjectPolicy.StoreFor(host, repo).Load().Policy,
                openQuestion: false, thresholdExceeded: false, host.IsWindows);
            // M3-24 (0): without the user's consent, Autonomous does not approve alone; the plan waits for `approve`.
            if (decision.Kind == ApprovalKind.SelfApprove && !(AutonomyConsents.For(paths, spec).TryGetValue(out var consent) && consent is not null))
                decision = new PlanApprovalDecision(ApprovalKind.WaitForApprove, [new(AutonomyCodes.ConsentMissing, "Autonomous needs the user's consent first")]);
            var approved = decision.Kind == ApprovalKind.SelfApprove ? ApprovalService.Commit(main, paths, folder) : null;
            return new PlanResult(outcome, paths.SpecDir(spec), decision, approved);
        }
    }
}
