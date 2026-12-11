using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>A part of a large repository offered on its own, with its rough cost (null: the model has no price).</summary>
public sealed record PartOffer(string Folder, int Files, decimal? Usd, int Minutes);

/// <summary>
/// M3-23: what the Board needs to offer the analysis, read without any model call (opening a project never spends, owner):
/// the Git state, the repository's size and parts, the notes for other AI tools, the profile if one exists, and the Deep
/// model with its price. <see cref="Binding"/> is set when no AI service can analyse yet (the offer is disabled with
/// "Connect an AI service"); the rest is still read.
/// </summary>
public sealed record IntakeOffer(GitHealth Health, RepoSurvey? Survey, IReadOnlyList<AgentNote> Notes, bool HasProfile)
{
    public string? Model { get; init; }

    public string? Connection { get; init; }

    public bool Priced { get; init; }

    /// <summary>The whole repository's estimate; null when unpriced or with no commit.</summary>
    public decimal? Usd { get; init; }

    public int Minutes { get; init; }

    public decimal Cap { get; init; } = IntakeEstimate.DefaultCapUsd;

    /// <summary>Too big to read at once: the parts are offered (gap2/IntakeEdges B).</summary>
    public bool Large { get; init; }

    public IReadOnlyList<PartOffer> Parts { get; init; } = [];

    public BindingError? Binding { get; init; }

    /// <summary>Tracked files at HEAD outside <c>.kodemancer</c>: the repository "has code" (principle 8: no file-name test).</summary>
    public bool HasCode => Survey is { Files: > 0 };
}

/// <summary>What the app asks the analysis to do (one part, a change to the profile).</summary>
public sealed record IntakeCall(string Repo)
{
    public string? Focus { get; init; }

    public string? Change { get; init; }

    public decimal? ProjectCapUsd { get; init; }

    public string? ConfigPath { get; init; }
}

/// <summary>M3-23: the project analysis for the app (no console), as <see cref="PlanService"/> is the planner's.</summary>
public static class IntakeService
{
    /// <summary>The offer, read from the repository, the config and the catalog only (no model call, no key sent anywhere).</summary>
    public static Result<IntakeOffer, HostingError> Read(HostContext host, string repo, Func<ModelCatalog> catalog, string? configPath, decimal? projectCap)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(catalog);
        var opened = GitRepository.Open(repo);
        if (!opened.TryGetValue(out var git))
            return HostingError.Of(opened.Error.ToString());
        using (git)
        {
            var health = GitHealth.Read(git);
            if (!health.TryGetValue(out var h))
                return new HostingError(health.Error.Code, health.Error.Detail);
            var root = git.WorkingDirectory ?? git.OpenedPath;
            var survey = h.NoCommits ? null : RepoSurvey.Read(git).TryGetValue(out var s) ? s : null;
            var offer = new IntakeOffer(h, survey, AgentNotes.Find(root), File.Exists(new DeliveryPaths(root).ProfileFile))
            {
                Cap = IntakeEstimate.Cap(projectCap),
            };
            var model = Model(host, root, catalog, configPath);
            if (!model.TryGetValue(out var m))
                return offer with { Binding = model.Error };
            var cap = offer.Cap;
            var files = survey?.Files ?? 0;
            var usd = IntakeEstimate.Usd(files, m.Pricing);
            return offer with
            {
                Model = m.Model,
                Connection = m.ConnectionId,
                Priced = m.Pricing is not null,
                Usd = usd,
                Minutes = IntakeEstimate.Minutes(files),
                Large = IntakeEstimate.IsLarge(files, usd, cap),
                Parts = survey is null ? [] : IntakeEstimate.Offered(survey)
                    .Select(p => new PartOffer(p.Folder, p.Files, IntakeEstimate.Usd(p.Files, m.Pricing), IntakeEstimate.Minutes(p.Files))).ToList(),
            };
        }
    }

    /// <summary>Runs the analysis (Deep tier, read-only, capped). Every expected failure is an outcome, never an exception.</summary>
    public static async Task<Result<IntakeOutcome, HostingError>> RunAsync(HostContext host, IntakeCall call, Func<ModelCatalog> catalog,
        Action<IntakeProgress>? onProgress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(catalog);
        var opened = DeliveryRepo.Open(host, call.Repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        string root;
        using (main)
            root = main.WorkingDirectory ?? main.OpenedPath;
        var loaded = ConfigFile.Load(host, call.ConfigPath, root);
        if (!loaded.TryGetValue(out var file))
            return HostingError.Of(loaded.Error);
        var binder = new ModelBinder(file.Config, catalog(), host, null);
        using var log = SessionLogs.For(new DeliveryPaths(root), "project", "intake");
        var session = new IntakeSession(t => DeliveryComposer.Bound(host, binder.Resolve(t)), new IntakeOptions
        {
            OnProgress = onProgress,
            OnEvent = SessionLogs.LoopEvents(log),
        });
        var outcome = await session.RunAsync(new IntakeRequest(root)
        {
            Focus = call.Focus,
            Change = call.Change,
            CapUsd = IntakeEstimate.Cap(call.ProjectCapUsd),
        }, ct).ConfigureAwait(false);
        log.Write("intake_end", ("end", outcome.End.ToString()), ("code", outcome.Code), ("usd", outcome.Cost.Amount));
        return outcome;
    }

    private static Result<ResolvedModel, BindingError> Model(HostContext host, string root, Func<ModelCatalog> catalog, string? configPath)
    {
        var loaded = ConfigFile.Load(host, configPath, root);
        if (!loaded.TryGetValue(out var file))
            return loaded.Error;
        return new ModelBinder(file.Config, catalog(), host, null).Resolve(ModelConfig.DefaultTier(AgentFunction.Plan));
    }
}
