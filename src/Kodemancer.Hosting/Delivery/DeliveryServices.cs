using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M3-02: a service failure. <see cref="Message"/> is plain language (names only, never a key; the caller redacts);
/// <see cref="Binding"/> is set when a config or binding error caused it, so the caller can word it.
/// </summary>
public sealed record HostingError(string Code, string Message, BindingError? Binding = null)
{
    /// <summary>The caller's input or the project's state is wrong (the CLI's usage exit).</summary>
    public const string Invalid = "invalid";

    public static HostingError Of(string message) => new(Invalid, message);

    public static HostingError Of(BindingError binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return new(Invalid, binding.Code, binding);
    }
}

/// <summary><c>deliver</c>: the run is composed and ready; <see cref="RunAsync"/> runs it. Owns the opened repository.</summary>
public sealed class PreparedDelivery(GitRepository main, DeliveryRunner runner, SpecFolder folder, IReadOnlyList<RunTask> tasks, DeliverySettings settings) : IDisposable
{
    public string SpecId => settings.SpecId;

    public int TaskCount => folder.Tasks.Tasks.Count;

    public AutonomyMode Autonomy => settings.Autonomy ?? AutonomyMode.Guided;

    public Task<RunReport> RunAsync(CancellationToken ct) => runner.RunAsync(settings.SpecId, tasks, ct, folder.Spec);

    public void Dispose() => main.Dispose();
}

/// <summary>What <c>unblock</c>/<c>accept</c> applied: a task's new status, or the final verification's (M2-18).</summary>
public sealed record UnblockOutcome(string? TaskId, DeliveryTaskStatus TaskStatus, FinalVerificationStatus? FinalStatus);

/// <summary>M2-13 <c>deliver</c>, <c>unblock</c> and <c>accept</c> (moved by M3-02): results, never console output.</summary>
public static class DeliveryService
{
    /// <summary>Opens the repository, loads the spec and the config and checks every tier binds before anything runs.</summary>
    /// <param name="listeners">M3-07: the app's live listeners and approval broker; null for the CLI.</param>
    public static Result<PreparedDelivery, HostingError> Prepare(HostContext host, string repo, DeliverySettings settings, string? configPath, Func<ModelCatalog> catalog,
        DeliveryListeners? listeners = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(catalog);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        var prepared = Prepare(host, main, settings, configPath, catalog, listeners);
        if (!prepared.IsSuccess)
            main.Dispose();
        return prepared;
    }

    private static Result<PreparedDelivery, HostingError> Prepare(HostContext host, GitRepository main, DeliverySettings settings, string? configPath, Func<ModelCatalog> catalog,
        DeliveryListeners? listeners)
    {
        var repo = main.WorkingDirectory ?? main.OpenedPath;
        var paths = new DeliveryPaths(repo);
        var loadedFolder = SpecFolder.Load(paths, settings.SpecId);
        if (!loadedFolder.TryGetValue(out var folder))
            return HostingError.Of(loadedFolder.Error.ToString());
        if (folder.Tasks.Problems.Count > 0)
            return HostingError.Of(string.Join("; ", folder.Tasks.Problems.Select(p => $"{p.FileName}: {p.Error}")));
        var allowed = Allowed(paths, settings);
        if (!allowed.TryGetValue(out var effective))
            return allowed.Error;
        // M3-15: the project's spending limits (Settings) and Supervised mode; only ever lowers a cap.
        var limited = ProjectSettingsStore.Apply(host, repo, effective);
        if (!limited.TryGetValue(out var withLimits))
            return limited.Error;
        settings = withLimits;
        var loaded = ConfigFile.Load(host, configPath, repo);
        if (!loaded.TryGetValue(out var file))
            return HostingError.Of(loaded.Error);
        var models = catalog();
        var binder = new ModelBinder(file.Config, models, host, null);
        if (DeliveryComposer.Unbound(binder, folder.Tasks.Tasks) is { } unbound)
            return HostingError.Of(unbound);
        if (Allowed(settings, binder, folder.Tasks.Tasks) is { } unpriced)
            return unpriced;
        // M3-27: the receipts state the price source of each model (or that none was found).
        Catalog.PriceNotes.RecordRun(binder, models, folder.Tasks.Tasks, paths, settings.SpecId, host.Time.GetUtcNow());
        var built = DeliveryComposer.Build(settings, host, main, paths, binder, listeners);
        if (!built.TryGetValue(out var runner))
            return HostingError.Of(built.Error);
        var runTasks = folder.RunTasks(paths);
        if (!runTasks.TryGetValue(out var tasks))
            return HostingError.Of(runTasks.Error.ToString());
        return new PreparedDelivery(main, runner, folder, tasks, settings);
    }

    /// <summary>
    /// M3-24: a paused project starts nothing (9); Autonomous needs a recorded consent (0), and its spending limit is the run's
    /// cap or, without one, the consent's (a consent without a limit and no run cap: no cap, owner 2026-12-10); a cap above an
    /// accepted limit needs a new consent. Codes, never display words.
    /// </summary>
    public static Result<DeliverySettings, HostingError> Allowed(DeliveryPaths paths, DeliverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        if (!ProjectPause.CheckNotPaused(paths).TryGetValue(out _))
            return new HostingError(AutonomyCodes.Paused, $"the project is paused, so {settings.SpecId} does not start until the project is resumed");
        if (settings.Autonomy != AutonomyMode.Autonomous)
            return settings;
        var consent = AutonomyConsents.For(paths, settings.SpecId);
        if (!consent.TryGetValue(out var found))
            return new HostingError(consent.Error.Code, consent.Error.Detail);
        if (found is null)
            return new HostingError(AutonomyCodes.ConsentMissing, $"Autonomous needs the user's consent for {settings.SpecId} or the project first");
        if (settings.MaxUsd is { } cap && found.SpendLimitUsd is { } accepted && cap > accepted)
            return new HostingError(AutonomyCodes.LimitAboveConsent,
                $"the spending limit {cap} USD is above the {found.SpendLimitUsd} USD accepted for Autonomous; record a new consent first");
        return settings with { MaxUsd = settings.MaxUsd ?? found.SpendLimitUsd };
    }

    /// <summary>
    /// M3-24 review F-06: Autonomous refuses up front, with <see cref="AutonomyCodes.NeedsPricedModel"/>, a model the catalog
    /// has no prices for when a spending limit is in force: it could never be measured, and every queued feature would park on
    /// it one by one. Without any cap an unpriced model may run Autonomous (its spend shows as unknown). Other modes are not
    /// concerned (their caps are checked where they are set).
    /// </summary>
    public static HostingError? Allowed(DeliverySettings settings, ModelBinder binder, IReadOnlyList<TaskDocument> tasks)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Autonomy != AutonomyMode.Autonomous || settings.MaxUsd is null || DeliveryComposer.Unpriced(binder, tasks) is not { } model)
            return null;
        return new HostingError(AutonomyCodes.NeedsPricedModel,
            $"Autonomous needs prices for every model it may call, so its spending limit can be measured; the catalog lists none for {model}");
    }

    /// <summary><c>unblock</c> and <c>accept</c> (Q12); the final-fix options (M2-18) go to <see cref="DeliveryRunner.ConfirmFinalFix"/>.</summary>
    /// <param name="shown">M3-34 review F-01: for <c>allow_files</c>, the paths the person was shown; another request now is refused.</param>
    public static Result<UnblockOutcome, HostingError> Unblock(HostContext host, string repo, DeliverySettings settings, string taskId, string option, string? note,
        IReadOnlyList<string>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(settings);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            var spec = settings.SpecId;
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var built = DeliveryComposer.Build(settings, host, main, paths, binder: null);
            if (!built.TryGetValue(out var runner))
                return HostingError.Of(built.Error);
            if (DeliveryRunner.FinalFixOptions.Any(o => o.Id == option))
            {
                // A final-fix answer names the proposed task; any other task id is a mistake, not a confirmation.
                var proposed = new StateStore(paths).Load(spec).TryGetValue(out var s) ? s.State?.Final?.Fix?.Id : null;
                if (proposed != taskId)
                    return HostingError.Of($"{RunnerCodes.TaskNotFound}: --option {option} answers the proposed final-fix task"
                        + (proposed is null ? $"; {spec} has none" : $" {proposed}, not {taskId}"));
                var confirmed = runner.ConfirmFinalFix(spec, option);
                return confirmed.TryGetValue(out var final) ? new UnblockOutcome(null, default, final.Status) : HostingError.Of(confirmed.Error.ToString());
            }
            var loadedFolder = SpecFolder.Load(paths, spec);
            if (!loadedFolder.TryGetValue(out var folder))
                return HostingError.Of(loadedFolder.Error.ToString());
            var task = folder.Tasks.Tasks.FirstOrDefault(t => t.Id == taskId) ?? FixDocument(paths, spec, taskId);
            if (task is null)
                return HostingError.Of($"spec {spec} has no task {taskId}");
            var applied = runner.Unblock(spec, task, option, note, shown);
            // M3-34 review F-01: the engine's code travels (the app tells grant_request_changed apart); the CLI prints "code: detail" as before.
            return applied.TryGetValue(out var state) ? new UnblockOutcome(task.Id, state.Status, null) : new HostingError(applied.Error.Code, applied.Error.Detail);
        }
    }

    /// <summary>
    /// M3-13 ("Check again" on Delivery): decides the hand-off of a completed feature to the user's branch once more, under the
    /// feature's run lock (<see cref="DeliveryRunner.HandoffAgain"/>). No model is bound or called.
    /// </summary>
    /// <param name="askForIdentity">M3-38: the app's check waits for a Git name and email instead of using the fallback.</param>
    public static Result<HandoffState, HostingError> CheckHandoff(HostContext host, string repo, string specId, bool askForIdentity = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrEmpty(specId);
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var built = DeliveryComposer.Build(new DeliverySettings(specId) { AskForIdentity = askForIdentity }, host, main, paths, binder: null);
            if (!built.TryGetValue(out var runner))
                return HostingError.Of(built.Error);
            var checkedAgain = runner.HandoffAgain(specId);
            return checkedAgain.TryGetValue(out var handoff) ? handoff : new HostingError(checkedAgain.Error.Code, checkedAgain.Error.Detail);
        }
    }

    private static TaskDocument? FixDocument(DeliveryPaths paths, string spec, string taskId) =>
        new StateStore(paths).Load(spec).TryGetValue(out var s) && s.State?.Final?.Fix is { } fix && fix.Id == taskId ? fix.ToDocument() : null;
}
