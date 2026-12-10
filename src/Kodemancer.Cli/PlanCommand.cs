using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;

namespace Kodemancer.Cli;

/// <summary>
/// M2-13 <c>plan</c>: one <see cref="PlannerSession"/> call (M2-16). Questions are printed and the command exits 11; the next
/// <c>plan</c> brings <c>--answer q=option</c> or <c>--decide</c> (RPL-033). Autonomous mode self-approves when M2-05 allows.
/// </summary>
public static class PlanCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var opened = DeliveryRepo.Open(host, cli.Repo!);
        if (!opened.TryGetValue(out var main))
            return DeliveryCommands.Fail(host, opened.Error);
        using (main)
        {
            var repo = main.WorkingDirectory ?? main.OpenedPath;
            var loaded = ConfigFile.Load(host, cli.Config, repo);
            if (!loaded.TryGetValue(out var file))
                return DeliveryCommands.Fail(host, CliApp.Describe(loaded.Error));
            var answers = new List<PlanAnswer>();
            foreach (var a in cli.Answers)
            {
                var parts = a.Split('=', 2);
                if (parts.Length != 2)
                    return DeliveryCommands.Fail(host, $"--answer must be <question>=<option>, got `{a}`");
                answers.Add(new PlanAnswer(parts[0].Trim(), parts[1].Trim()));
            }
            var binder = new ModelBinder(file.Config, CliApp.Catalog(host, warn: true), host, null);
            using var log = SessionLogs.For(new DeliveryPaths(repo), DeliveryIds.IsValid(cli.SpecId!) ? cli.SpecId! : "invalid", "plan");
            var observer = new RunObserver(host.Err, log);
            Func<Tier, Result<ResolvedModel, BindingError>> resolve = t => DeliverCommand.Bound(host, binder.Resolve(t));
            var session = new PlannerSession(resolve, new PlannerOptions
            {
                OnEvent = observer.Loop,
                Budget = cli.MaxUsd is { } usd ? new RunBudget(MaxUsd: usd) : null,
                // M2-17: one advisory review pass, off by default.
                PlanReview = cli.Flags.Contains("--plan-review") ? new PlanReviewer(t => DeliverCommand.Bound(host, binder.Resolver.ResolveReviewer(t))) : null,
            });
            var outcome = await session.RunAsync(new PlannerRequest(repo, cli.SpecId!, cli.Task ?? "", answers.Count > 0 ? answers : null, cli.Flags.Contains("--decide")), ct)
                .ConfigureAwait(false);
            log.Write("plan_end", ("end", outcome.End.ToString()), ("code", outcome.Code), ("usd", outcome.Cost.Amount));
            foreach (var issue in outcome.Review?.Issues ?? [])
                host.Out.WriteLine($"review ({issue.Kind}){(issue.Task is null ? "" : " [" + issue.Task + "]")}: {issue.Text}");
            return outcome.End switch
            {
                PlannerEnd.Planned => Planned(cli, host, main, outcome),
                PlannerEnd.NeedsYou => Questions(cli, host, outcome),
                PlannerEnd.BudgetExceeded => Stop(host, outcome, ExitCodes.Budget),
                PlannerEnd.Cancelled => Stop(host, outcome, ExitCodes.Cancelled),
                PlannerEnd.PlanHasErrors => Stop(host, outcome, ExitCodes.NeedsYou),
                _ => Stop(host, outcome, ExitCodes.ProviderFailed),
            };
        }
    }

    private static int Planned(CliArgs cli, CliHost host, Kodemancer.Core.Git.GitRepository main, PlannerOutcome outcome)
    {
        foreach (var w in outcome.Report?.Warnings ?? [])
            host.Err.WriteLine($"warning: {w.Code}: {w.Detail}");
        var repo = main.WorkingDirectory ?? main.OpenedPath;
        var paths = new DeliveryPaths(repo);
        host.Out.WriteLine($"planned {cli.SpecId}: {paths.SpecDir(cli.SpecId!)}");
        if (cli.Autonomy == AutonomyMode.Autonomous && SpecFolder.Load(paths, cli.SpecId!).TryGetValue(out var folder))
        {
            var decision = PlanApproval.Decide(AutonomyMode.Autonomous, outcome.Report!, folder.Tasks, RunCommand.PolicyStoreFor(host, repo).Load().Policy,
                openQuestion: false, thresholdExceeded: false, host.IsWindows);
            if (decision.Kind == ApprovalKind.SelfApprove)
                return DeliveryCommands.Approve(host, main, paths, folder);
            foreach (var r in decision.Reasons)
                host.Out.WriteLine($"needs approve: {r.Code}: {r.Detail}");
        }
        host.Out.WriteLine($"review the files, then run `kodemancer approve {cli.SpecId} --repo <path>`");
        return ExitCodes.NeedsYou;
    }

    private static int Questions(CliArgs cli, CliHost host, PlannerOutcome outcome)
    {
        if (outcome.Detail is { } detail)
            host.Err.WriteLine($"{outcome.Code}: {detail}");
        foreach (var q in outcome.Questions)
        {
            host.Out.WriteLine($"{q.Id}: {q.Text}");
            foreach (var o in q.Options)
                host.Out.WriteLine($"  {o.Id}: {o.Text}{(o.Id == q.Recommended ? " (recommended: " + q.Why + ")" : "")}");
        }
        host.Out.WriteLine($"answer with `kodemancer plan {cli.SpecId} --repo <path> --answer <question>=<option>...` or `--decide`");
        return ExitCodes.NeedsYou;
    }

    private static int Stop(CliHost host, PlannerOutcome outcome, int code)
    {
        host.Err.WriteLine($"plan stopped: {outcome.Code}{(outcome.Detail is null ? "" : ": " + Kodemancer.Core.Permissions.SecretRedactor.Redact(outcome.Detail))}");
        foreach (var e in outcome.Errors)
            host.Err.WriteLine($"  {e.Code}{(e.TaskId is null ? "" : " [" + e.TaskId + "]")}: {e.Detail}");
        return code;
    }
}
