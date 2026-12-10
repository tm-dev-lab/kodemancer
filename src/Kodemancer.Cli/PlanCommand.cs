using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Cli;

/// <summary>
/// M2-13 <c>plan</c> over <see cref="PlanService"/> (M2-16). Questions are printed and the command exits 11; the next
/// <c>plan</c> brings <c>--answer q=option</c> or <c>--decide</c> (RPL-033). Autonomous mode self-approves when M2-05 allows.
/// </summary>
public static class PlanCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var request = new PlanRequest(cli.Repo!, cli.SpecId!)
        {
            Task = cli.Task,
            Answers = cli.Answers,
            Decide = cli.Flags.Contains("--decide"),
            Restart = cli.Flags.Contains("--restart"),
            PlanReview = cli.Flags.Contains("--plan-review"), // M2-17: off by default
            Autonomy = cli.Autonomy,
            MaxUsd = cli.MaxUsd,
            ConfigPath = cli.Config,
        };
        // Progress lines go to stderr as the session runs; the session log is the service's.
        var progress = new RunObserver(host.Err, SessionLog.Disabled);
        var catalog = await CliApp.CatalogAsync(host, CliApp.ConfigOrNull(host, cli.Config, cli.Repo), ct, spendCap: true).ConfigureAwait(false); // F-04: a cap may come from the consent, and spend shows in report
        var ran = await PlanService.RunAsync(host.Context, request, () => catalog, progress.Loop, ct).ConfigureAwait(false);
        if (!ran.TryGetValue(out var result))
            return DeliveryCommands.Fail(host, ran.Error);
        var outcome = result.Outcome;
        foreach (var issue in outcome.Review?.Issues ?? [])
            host.Out.WriteLine($"review ({issue.Kind}){(issue.Task is null ? "" : " [" + issue.Task + "]")}: {issue.Text}");
        return outcome.End switch
        {
            PlannerEnd.Planned => Planned(cli, host, result),
            PlannerEnd.NeedsYou => Questions(cli, host, outcome),
            PlannerEnd.BudgetExceeded => Stop(host, outcome, ExitCodes.Budget),
            PlannerEnd.Cancelled => Stop(host, outcome, ExitCodes.Cancelled),
            PlannerEnd.PlanHasErrors => Stop(host, outcome, ExitCodes.NeedsYou),
            _ => Stop(host, outcome, FailedExit(outcome.Code)),
        };
    }

    /// <summary>
    /// M3-25 review F-01: 5 is kept for the model or provider. A refusal before any model call (approved spec, restart
    /// misuse, invalid id, a spec folder the planner did not write) is a usage error, 2; a disk error is 1, a
    /// retryable stop (as for <c>deliver</c>).
    /// </summary>
    internal static int FailedExit(string code) => code switch
    {
        PlannerCodes.RestartApproved or PlannerCodes.SpecInDelivery or PlannerCodes.RestartNeedsRequest or PlannerCodes.RestartWithAnswer
            or DeliveryCodes.InvalidId or ApprovalCodes.SpecFolderExists => ExitCodes.Usage,
        DeliveryCodes.IoError => ExitCodes.Internal,
        _ => ExitCodes.ProviderFailed,
    };

    private static int Planned(CliArgs cli, CliHost host, PlanResult result)
    {
        foreach (var w in result.Outcome.Report?.Warnings ?? [])
            host.Err.WriteLine($"warning: {w.Code}: {w.Detail}");
        host.Out.WriteLine($"planned {cli.SpecId}: {result.SpecDir}");
        if (result.SelfApproved is { } approved)
            return DeliveryCommands.Print(host, approved);
        foreach (var r in result.Decision?.Reasons ?? [])
            host.Out.WriteLine($"needs approve: {r.Code}: {r.Detail}");
        host.Out.WriteLine($"review the files, then run `kodemancer approve {cli.SpecId} --repo <path>`");
        return ExitCodes.NeedsYou;
    }

    private static int Questions(CliArgs cli, CliHost host, PlannerOutcome outcome)
    {
        if (outcome.Code == PlannerCodes.PendingQuestions)
        {
            // M3-25: the new request is not silently dropped; say so and how to go on or start over.
            host.Err.WriteLine($"{outcome.Code}: {cli.SpecId} has {outcome.Questions.Count} pending question(s) from an earlier request. "
                + "Your new request was not used.");
            host.Err.WriteLine($"To start over with the new request: `kodemancer plan {cli.SpecId} --repo <path> --restart \"<request>\"` "
                + "(discards the draft, including your edits)");
        }
        else if (outcome.Detail is { } detail)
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
