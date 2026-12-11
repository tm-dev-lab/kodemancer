using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Intake;

/// <summary>One analysis the app asks for: the whole repository or one part, or a change to the profile (owner Q4).</summary>
public sealed record IntakeRun(string Root)
{
    public string? Focus { get; init; }

    public string? Change { get; init; }
}

/// <summary>
/// How an analysis ended: codes only; the profile is read back from disk. Review F-03: <see cref="Usd"/> is null when what was
/// spent is not known (the run ended on an unexpected error); <see cref="Unpriced"/> says the model has no price, so the
/// amount is not what was spent. Neither is ever shown as "Nothing was spent".
/// </summary>
public sealed record IntakeRunResult(IntakeEnd End, string Code, string? Detail, decimal? Usd)
{
    public bool Unpriced { get; init; }
}

/// <summary>
/// M3-23's seam: the offer (read without a model call), the analysis (the Deep tier, read-only), the rebuild of a
/// cloned project's local state, and the project's command list ("Let the AI run these commands without asking?"). The real
/// one is <see cref="HostedIntake"/>; tests use the fake model behind it, and the UI scenes a <see cref="ScriptedIntake"/>.
/// </summary>
public interface IIntake
{
    Task<Result<IntakeOffer, PresentationError>> ReadAsync(string root);

    Task<IntakeRunResult> RunAsync(IntakeRun run, Action<IntakeProgress> progress, CancellationToken ct);

    Task<RebuildReport> RebuildAsync(string root, DateTimeOffset now);

    IPolicyStore Commands(string root);
}

/// <summary>The real intake over Hosting's <see cref="IntakeService"/> and <see cref="ProjectRebuild"/>, each off the UI thread.</summary>
public sealed class HostedIntake(HostContext host, string? configPath = null, Func<ModelCatalog>? catalog = null, Func<string, decimal?>? projectCap = null)
    : IIntake
{
    private readonly Func<ModelCatalog> _catalog = catalog ?? (() => CatalogService.For(host).Current);
    private readonly Func<string, decimal?> _cap = projectCap ?? (_ => null);

    public Task<Result<IntakeOffer, PresentationError>> ReadAsync(string root) => Task.Run(() =>
    {
        var read = IntakeService.Read(host, root, _catalog, configPath, _cap(root));
        return read.TryGetValue(out var offer)
            ? Result.Ok<IntakeOffer, PresentationError>(offer)
            : Result.Fail<IntakeOffer, PresentationError>(new PresentationError(read.Error.Code, read.Error.Message));
    });

    public async Task<IntakeRunResult> RunAsync(IntakeRun run, Action<IntakeProgress> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(progress);
        var call = new IntakeCall(run.Root) { Focus = run.Focus, Change = run.Change, ProjectCapUsd = _cap(run.Root), ConfigPath = configPath };
        decimal? seen = null; // review F-03: the last spend reported, for the paths that end without an outcome
        void Seen(IntakeProgress p)
        {
            seen = p.Usd;
            progress(p);
        }
        try
        {
            var ran = await Task.Run(() => IntakeService.RunAsync(host, call, _catalog, Seen, ct), ct).ConfigureAwait(false);
            return ran.TryGetValue(out var o)
                ? new IntakeRunResult(o.End, o.Code, o.Detail, o.Cost.Amount) { Unpriced = !o.Priced }
                : new IntakeRunResult(IntakeEnd.Failed, ran.Error.Binding is not null ? Core.Delivery.Planner.PlannerCodes.PlannerUnavailable : ran.Error.Code,
                    ran.Error.Message, seen ?? 0m); // nothing ran past the model's resolution unless a step reported spend
        }
        catch (OperationCanceledException)
        {
            return new IntakeRunResult(IntakeEnd.Stopped, IntakeCodes.Stopped, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new IntakeRunResult(IntakeEnd.Failed, Core.Delivery.DeliveryCodes.IoError, ex.Message, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = PlannerCallCodes.Internal(ex);
            return new IntakeRunResult(IntakeEnd.Failed, error.Code, error.Detail, null);
        }
    }

    /// <summary>M3-36: on every open, damaged settings files are set aside and reset first (Settings says so), then M3-23's rebuild.</summary>
    public async Task<RebuildReport> RebuildAsync(string root, DateTimeOffset now)
    {
        // Review (Windows CI hang): the repair never stops the project opening. It runs off the UI thread, starts no
        // process (files only), and anything it throws is traced and skipped: the rebuild and the Board still come.
        await Task.Run(() => IntakeRebuild.Guard("settings repair", () => SettingsRepair.Repair(host, configPath, root, now))).ConfigureAwait(false);
        return await IntakeRebuild.RunAsync(root, now).ConfigureAwait(false);
    }

    public IPolicyStore Commands(string root) => ProjectPolicy.StoreFor(host, root);

    /// <summary>The project's own spending limit per feature (Settings): the analysis' only limit (M3-35: none by default).</summary>
    public static Func<string, decimal?> ProjectLimit(HostContext host) =>
        root => ProjectSettingsStore.Load(host, root).TryGetValue(out var loaded) ? loaded.Settings.FeatureLimitUsd : null;
}

/// <summary>
/// The UI scenes' intake (launch option <c>--intake</c>): the offer is read from the repository with a fixed, priced
/// model (never a key or a catalog download); <c>hold</c> runs until stopped, showing the steps up to reading the code;
/// <c>none</c> has no AI service (the default where no intake is wired). Nothing calls a model; the command list is kept in memory.
/// </summary>
public sealed class ScriptedIntake(string script) : IIntake
{
    public const string Hold = "hold";
    public const string None = "none";

    public const string SceneModel = "claude-sonnet-4-5";

    private readonly InMemoryPolicyStore _commands = new(CommandPolicy.Empty);

    public static bool IsKnown(string? script) => script is Hold or None;

    public Task<Result<IntakeOffer, PresentationError>> ReadAsync(string root) => Task.Run(() =>
    {
        var host = new HostContext { GetEnv = _ => null, IsWindows = OperatingSystem.IsWindows(), CurrentDirectory = root };
        var read = IntakeService.Read(host, root, () => ModelCatalog.Empty, Path.Combine(root, ".no-config.json"), null);
        if (!read.TryGetValue(out var offer))
            return Result.Fail<IntakeOffer, PresentationError>(new PresentationError(read.Error.Code, read.Error.Message));
        if (script == None)
            return Result.Ok<IntakeOffer, PresentationError>(offer);
        return Result.Ok<IntakeOffer, PresentationError>(offer with
        {
            Binding = null,
            Model = SceneModel,
            Connection = "Anthropic",
            Priced = true,
            Large = IntakeEstimate.IsLarge(offer.Survey?.Files ?? 0),
            Parts = offer.Survey is null ? [] : IntakeEstimate.Offered(offer.Survey).Select(p => new PartOffer(p.Folder, p.Files)).ToList(),
        });
    });

    public async Task<IntakeRunResult> RunAsync(IntakeRun run, Action<IntakeProgress> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (script == None)
            return new IntakeRunResult(IntakeEnd.Failed, Core.Delivery.Planner.PlannerCodes.PlannerUnavailable, "no AI service (scripted)", 0m);
        progress(new IntakeProgress(IntakeStep.FindBuild, 0.12m));
        progress(new IntakeProgress(IntakeStep.ReadNotes, 0.18m));
        progress(new IntakeProgress(IntakeStep.ReadCode, 0.41m));
        try
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // stopped: the call ends as the real one does
        }
        return new IntakeRunResult(IntakeEnd.Stopped, IntakeCodes.Stopped, null, 0.41m);
    }

    public Task<RebuildReport> RebuildAsync(string root, DateTimeOffset now) => IntakeRebuild.RunAsync(root, now);

    public IPolicyStore Commands(string root) => _commands;
}

/// <summary>
/// M3-23 edge A, as both intakes run it on every open (M3-36: then damaged state files, rebuilt from Git the same way, without
/// the card): a folder that cannot be read or written becomes a coded problem on the
/// rebuilt card, never an exception that stops the project opening.
/// </summary>
public static class IntakeRebuild
{
    /// <summary>M3-36: a repair on open that fails is traced and skipped (default result), never thrown into the open path.</summary>
    public static T? Guard<T>(string what, Func<T> repair)
    {
        ArgumentNullException.ThrowIfNull(repair);
        try
        {
            return repair();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"{what} skipped: {ex.GetType().Name} {ex.Message}");
            return default;
        }
    }

    public static Task<RebuildReport> RunAsync(string root, DateTimeOffset now) => Task.Run(() =>
    {
        try
        {
            var cloned = ProjectRebuild.Needed(root) ? ProjectRebuild.Run(root, now) : RebuildReport.None;
            // M3-36: a damaged state file is rebuilt from Git too. Not the clone's card ("set up on another computer" would be
            // untrue): the feature simply shows again on the Board; what Git cannot rebuild stays as the Board shows it today.
            // In-process Git only (no git process, no prompt); guarded so the clone's report is returned whatever happens here.
            var repaired = Guard("state repair", () => ProjectRebuild.RepairDamaged(root, now));
            foreach (var problem in repaired?.Problems ?? [])
                System.Diagnostics.Trace.TraceWarning($"damaged state not rebuilt: {problem.Code} {problem.Detail}");
            return cloned;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new RebuildReport(0, [], [new Core.Delivery.DeliveryError(Core.Delivery.DeliveryCodes.IoError, ex.Message)]);
        }
    });
}
