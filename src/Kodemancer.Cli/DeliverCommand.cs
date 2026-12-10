using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.PowerShell;

namespace Kodemancer.Cli;

/// <summary>
/// M2-13 <c>deliver</c>, <c>unblock</c> and <c>accept</c>: a thin composition of the Core runner (M2-11/12), the executor,
/// proof, reviewer and integration services, bound to models exactly as <c>run</c> binds them.
/// </summary>
public static class DeliverCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        if (!DeliveryRepo.Open(host, cli.Repo!).TryGetValue(out var main))
            return Usage(host, DeliveryRepo.Open(host, cli.Repo!).Error);
        using (main)
        {
            var repo = main.WorkingDirectory ?? main.OpenedPath;
            var paths = new DeliveryPaths(repo);
            if (!SpecFolder.Load(paths, cli.SpecId!).TryGetValue(out var folder))
                return Usage(host, SpecFolder.Load(paths, cli.SpecId!).Error.ToString());
            if (folder.Tasks.Problems.Count > 0)
                return Usage(host, string.Join("; ", folder.Tasks.Problems.Select(p => $"{p.FileName}: {p.Error}")));
            var loaded = ConfigFile.Load(host, cli.Config, repo);
            if (!loaded.TryGetValue(out var file))
                return Usage(host, CliApp.Describe(loaded.Error));
            var binder = new ModelBinder(file.Config, CliApp.Catalog(host, warn: true), host, null);
            if (Unbound(binder, folder.Tasks.Tasks) is { } unbound)
                return Usage(host, CliApp.Describe(unbound));
            var built = Build(cli, host, main, paths, binder);
            if (!built.TryGetValue(out var runner))
                return Usage(host, built.Error);
            if (!folder.RunTasks(paths).TryGetValue(out var runTasks))
                return Usage(host, folder.RunTasks(paths).Error.ToString());
            host.Err.WriteLine($"kodemancer deliver: {cli.SpecId} ({folder.Tasks.Tasks.Count} tasks, {cli.Autonomy ?? AutonomyMode.Guided})");
            var report = await runner.RunAsync(cli.SpecId!, runTasks, ct, folder.Spec).ConfigureAwait(false);
            Print(host, report);
            return ExitCodes.For(report);
        }
    }

    /// <summary><c>unblock</c> and <c>accept</c> (Q12); the final-fix options (M2-18) go to <see cref="DeliveryRunner.ConfirmFinalFix"/>.</summary>
    public static int Unblock(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        if (!DeliveryRepo.Open(host, cli.Repo!).TryGetValue(out var main))
            return Usage(host, DeliveryRepo.Open(host, cli.Repo!).Error);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var built = Build(cli, host, main, paths, binder: null);
            if (!built.TryGetValue(out var runner))
                return Usage(host, built.Error);
            if (DeliveryRunner.FinalFixOptions.Any(o => o.Id == cli.Option))
            {
                // A final-fix answer names the proposed task; any other task id is a mistake, not a confirmation.
                var proposed = new StateStore(paths).Load(cli.SpecId!).TryGetValue(out var s) ? s.State?.Final?.Fix?.Id : null;
                if (proposed != cli.TaskId)
                    return Usage(host, $"{RunnerCodes.TaskNotFound}: --option {cli.Option} answers the proposed final-fix task"
                        + (proposed is null ? $"; {cli.SpecId} has none" : $" {proposed}, not {cli.TaskId}"));
                var confirmed = runner.ConfirmFinalFix(cli.SpecId!, cli.Option!);
                return Answer(host, confirmed.IsSuccess ? null : confirmed.Error, $"final verification: {(confirmed.IsSuccess ? confirmed.Value.Status : default)}");
            }
            if (!SpecFolder.Load(paths, cli.SpecId!).TryGetValue(out var folder))
                return Usage(host, SpecFolder.Load(paths, cli.SpecId!).Error.ToString());
            var task = folder.Tasks.Tasks.FirstOrDefault(t => t.Id == cli.TaskId) ?? FixDocument(paths, cli.SpecId!, cli.TaskId!);
            if (task is null)
                return Usage(host, $"spec {cli.SpecId} has no task {cli.TaskId}");
            var applied = runner.Unblock(cli.SpecId!, task, cli.Option!, cli.Note);
            return Answer(host, applied.IsSuccess ? null : applied.Error, $"{task.Id}: {(applied.IsSuccess ? applied.Value.Status : default)}; run `kodemancer deliver` to continue");
        }
    }

    /// <summary>The one place <see cref="RunnerOptions"/> is built from the command line.</summary>
    internal static RunnerOptions Options(CliArgs cli, CliHost host) => new()
    {
        Mode = cli.Autonomy ?? AutonomyMode.Guided,
        FinalVerification = cli.Flags.Contains("--final-verification"), // M2-18, off by default (O5 until M2-21)
        SpecBudget = cli.MaxUsd is { } usd ? new RunBudget(MaxUsd: usd) : null,
        // M2-15: after a host-setup wait, commands see what the setup installed (the registry on Windows; tests fake it).
        RefreshHostEnvironment = () => HostSetupResume.ApplyToProcess(host.HostEnvironment),
        CrashPoint = host.CrashPoint,
    };

    /// <param name="binder">Null for <c>unblock</c>/<c>accept</c>: they never reach a model.</param>
    private static Result<DeliveryRunner, string> Build(CliArgs cli, CliHost host, GitRepository main, DeliveryPaths paths, ModelBinder? binder)
    {
        var layout = WorktreeLayout.For(main, host.LocalDataRoot);
        var identity = GitIdentity.Resolve(main);
        if (!layout.TryGetValue(out var wt) || !identity.TryGetValue(out var who))
            return Result.Fail<DeliveryRunner, string>($"git: {(layout.IsSuccess ? identity.Error.ToString() : layout.Error.ToString())}");
        // The same proof settings as setup-done (M2-15): the project's denied patterns narrow what may run.
        var proof = new ProofRunner(host.CommandRunner(), new ProofOptions { Policy = RunCommand.PolicyStoreFor(host, main.WorkingDirectory ?? main.OpenedPath).Load().Policy });
        // DLV-068: the base proof of an integration is never cancelled mid-way.
        var integration = new IntegrationService(main, wt, new StateStore(paths), who, (p, w, sha) => proof.RunAsync(p, w, sha, false, CancellationToken.None),
            new IntegrationOptions { CrashPoint = host.CrashPoint });
        var resolve = (Tier t) => Bound(host, binder!.Resolve(t));
        var executor = new LoggedExecutor(tier => !resolve(TierPolicy.ModelTier(tier)).TryGetValue(out var m) ? null : new ExecutorHost
        {
            Backend = m.Backend,
            Model = m.Model,
            Connection = m.ConnectionId,
            Pricer = m.Pricing is { } price ? price.Price : null,
            PolicyFor = r => new ModeOverrideStore(RunCommand.PolicyStoreFor(host, r), cli.Mode),
            Shell = ShellParser.Instance,
            Identity = who,
            Configure = o => m.Apply(o).TryGetValue(out var applied) ? applied : o,
        }, paths);
        var reviewer = new LoggedReviewer(t => Bound(host, binder!.Resolver.ResolveReviewer(t)), paths, cli.SpecId!);
        return new DeliveryRunner(main, wt, who, executor, proof, reviewer, integration, Options(cli, host));
    }

    /// <summary>
    /// Every executor tier the escalation ladder can reach (the planned tier up to complex, by rejection or by
    /// <c>retry_higher_tier</c>) and its reviewer must bind before the run starts; the first that does not is returned.
    /// </summary>
    internal static BindingError? Unbound(ModelBinder binder, IReadOnlyList<TaskDocument> tasks)
    {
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

    internal static Result<ResolvedModel, BindingError> Bound(CliHost host, Result<ResolvedModel, BindingError> r) =>
        r.TryGetValue(out var m) && host.BackendOverride is { } fake ? m with { Backend = fake(m) } : r;

    internal static void Print(CliHost host, RunReport report)
    {
        // M2-12: reconcile flags repeat every run; one line per code, with a count.
        foreach (var g in report.Warnings.GroupBy(w => w.Code))
            host.Err.WriteLine($"warning: {g.Key}{(g.Count() > 1 ? $" (x{g.Count()})" : "")}: {Redact(g.First().Detail)}");
        host.Out.WriteLine($"{report.End}: {report.Code}{(report.TaskId is null ? "" : " [" + report.TaskId + "]")}: {Redact(report.Detail)}");
        if (report.Handoff is { } handoff)
            host.Out.WriteLine(DeliveryCommands.HandoffLine(handoff).TrimStart());
        if (report.Pending.Count > 0)
            host.Out.WriteLine("pending: " + string.Join(", ", report.Pending));
        if (report.End is RunEnd.Blocked or RunEnd.NeedsYou)
            host.Out.WriteLine("run `kodemancer status` for the options, then `kodemancer unblock <spec> <task> --option <id>`");
    }

    private static string Redact(string text) => Kodemancer.Core.Permissions.SecretRedactor.Redact(text);

    private static TaskDocument? FixDocument(DeliveryPaths paths, string spec, string taskId) =>
        new StateStore(paths).Load(spec).TryGetValue(out var s) && s.State?.Final?.Fix is { } fix && fix.Id == taskId ? fix.ToDocument() : null;

    private static int Answer(CliHost host, DeliveryError? error, string done)
    {
        if (error is not null)
            return Usage(host, error.ToString());
        host.Out.WriteLine(done);
        return ExitCodes.Done;
    }

    private static int Usage(CliHost host, string message)
    {
        host.Err.WriteLine("error: " + Redact(message));
        return ExitCodes.Usage;
    }
}

/// <summary>
/// One JSONL log per executor session, under <c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;/</c> (git-ignored). A tier that
/// stopped binding after the up-front check (a key removed mid-run) ends the session as a coded failure, never an exception.
/// </summary>
internal sealed class LoggedExecutor(Func<TaskTier, ExecutorHost?> hostFor, DeliveryPaths paths) : ITaskExecutor
{
    public const string TierUnbound = "tier_unbound";

    public string ModelFor(TaskTier tier) => hostFor(tier)?.Model ?? TierUnbound;

    public async Task<ExecutorOutcome> RunAsync(ExecutorRequest request, TaskTier tier, CancellationToken ct)
    {
        if (hostFor(tier) is not { } host)
            return new ExecutorOutcome(ExecutorEnd.Failed, TierUnbound) { Detail = $"no model is bound for the {tier} tier; check the config" };
        using var log = SessionLogs.For(paths, request.SpecId, request.Brief.Task.Id);
        var observer = new RunObserver(TextWriter.Null, log);
        log.Write("session_start", ("role", "executor"), ("task", request.Brief.Task.Id), ("model", host.Model), ("tier", tier.ToString()));
        var outcome = await new ExecutorSession(host with { Configure = o => (host.Configure?.Invoke(o) ?? o) with { OnEvent = observer.Loop } })
            .RunAsync(request, ct).ConfigureAwait(false);
        log.Write("session_end", ("end", outcome.End.ToString()), ("code", outcome.Code));
        return outcome;
    }
}

/// <summary>One JSONL log per reviewer session, next to the executor's.</summary>
internal sealed class LoggedReviewer(Func<Tier, Result<ResolvedModel, BindingError>> resolve, DeliveryPaths paths, string specId) : ITaskReviewer
{
    public async Task<ReviewSessionResult> RunAsync(ReviewRequest request, CancellationToken ct)
    {
        using var log = SessionLogs.For(paths, specId, request.Task.Id);
        var observer = new RunObserver(TextWriter.Null, log);
        log.Write("session_start", ("role", "reviewer"), ("task", request.Task.Id));
        var result = await new ReviewerSession(resolve, new ReviewSessionOptions { OnEvent = observer.Loop }).RunAsync(request, ct).ConfigureAwait(false);
        log.Write("session_end", ("status", result.Status.ToString()), ("model", result.ReviewerModel));
        return result;
    }
}

internal static class SessionLogs
{
    /// <summary>M2-13 review F-02: a log only ever lands in a git-ignored folder; without the ignore file, no log.</summary>
    public static SessionLog For(DeliveryPaths paths, string spec, string task)
    {
        if (!paths.EnsureGitIgnore().IsSuccess)
            return SessionLog.Disabled;
        try
        {
            return SessionLog.Create(Path.Combine(paths.Root, "logs", spec, task));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SessionLog.Disabled;
        }
    }
}
