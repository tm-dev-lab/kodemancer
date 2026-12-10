using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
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
        var loaded = ConfigFile.Load(host, configPath, repo);
        if (!loaded.TryGetValue(out var file))
            return HostingError.Of(loaded.Error);
        var binder = new ModelBinder(file.Config, catalog(), host, null);
        if (DeliveryComposer.Unbound(binder, folder.Tasks.Tasks) is { } unbound)
            return HostingError.Of(unbound);
        var built = DeliveryComposer.Build(settings, host, main, paths, binder, listeners);
        if (!built.TryGetValue(out var runner))
            return HostingError.Of(built.Error);
        var runTasks = folder.RunTasks(paths);
        if (!runTasks.TryGetValue(out var tasks))
            return HostingError.Of(runTasks.Error.ToString());
        return new PreparedDelivery(main, runner, folder, tasks, settings);
    }

    /// <summary><c>unblock</c> and <c>accept</c> (Q12); the final-fix options (M2-18) go to <see cref="DeliveryRunner.ConfirmFinalFix"/>.</summary>
    public static Result<UnblockOutcome, HostingError> Unblock(HostContext host, string repo, DeliverySettings settings, string taskId, string option, string? note)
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
            var applied = runner.Unblock(spec, task, option, note);
            return applied.TryGetValue(out var state) ? new UnblockOutcome(task.Id, state.Status, null) : HostingError.Of(applied.Error.ToString());
        }
    }

    private static TaskDocument? FixDocument(DeliveryPaths paths, string spec, string taskId) =>
        new StateStore(paths).Load(spec).TryGetValue(out var s) && s.State?.Final?.Fix is { } fix && fix.Id == taskId ? fix.ToDocument() : null;
}
