using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Cli;

/// <summary>
/// M2-13 <c>deliver</c>, <c>unblock</c> and <c>accept</c>: a thin shell over <see cref="DeliveryService"/> (M3-02), which
/// composes the Core runner (M2-11/12) with the executor, proof, reviewer and integration services.
/// </summary>
public static class DeliverCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var catalog = await CliApp.CatalogAsync(host, CliApp.ConfigOrNull(host, cli.Config, cli.Repo), ct, spendCap: true).ConfigureAwait(false); // F-04: Autonomous caps at the consent's limit without --max-usd
        var prepared = DeliveryService.Prepare(host.Context, cli.Repo!, Settings(cli), cli.Config, () => catalog);
        if (!prepared.TryGetValue(out var delivery))
            return DeliveryCommands.Fail(host, prepared.Error);
        using (delivery)
        {
            host.Err.WriteLine($"kodemancer deliver: {delivery.SpecId} ({delivery.TaskCount} tasks, {delivery.Autonomy})");
            var report = await delivery.RunAsync(ct).ConfigureAwait(false);
            Print(host, report);
            return ExitCodes.For(report);
        }
    }

    /// <summary><c>unblock</c> and <c>accept</c> (Q12); the final-fix options (M2-18) confirm the proposed final-fix task.</summary>
    public static int Unblock(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var shown = cli.Paths?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); // M3-34 review F-01
        var applied = DeliveryService.Unblock(host.Context, cli.Repo!, Settings(cli), cli.TaskId!, cli.Option!, cli.Note, shown);
        if (!applied.TryGetValue(out var outcome))
            return DeliveryCommands.Fail(host, applied.Error);
        host.Out.WriteLine(outcome.FinalStatus is { } final
            ? $"final verification: {final}"
            : $"{outcome.TaskId}: {outcome.TaskStatus}; run `kodemancer deliver` to continue");
        return ExitCodes.Done;
    }

    /// <summary>The delivery settings the command line asks for.</summary>
    internal static DeliverySettings Settings(CliArgs cli) => new(cli.SpecId!)
    {
        Autonomy = cli.Autonomy,
        Mode = cli.Mode,
        MaxUsd = cli.MaxUsd,
        FinalVerification = cli.Flags.Contains("--final-verification"), // M2-18, off by default (O5 until M2-21)
    };

    /// <summary>The <see cref="RunnerOptions"/> the command line builds (one place: <see cref="DeliveryComposer.Options"/>).</summary>
    internal static RunnerOptions Options(CliArgs cli, CliHost host) => DeliveryComposer.Options(Settings(cli), host.Context);

    internal static void Print(CliHost host, RunReport report)
    {
        // M2-12: reconcile flags repeat every run; one line per code, with a count.
        foreach (var g in report.Warnings.GroupBy(w => w.Code))
            host.Err.WriteLine($"warning: {g.Key}{(g.Count() > 1 ? $" (x{g.Count()})" : "")}: {Redact(g.First().Detail)}");
        host.Out.WriteLine($"{report.End}: {report.Code}{(report.TaskId is null ? "" : " [" + report.TaskId + "]")}: {Redact(report.Detail)}");
        if (report.Handoff is { } handoff)
        {
            host.Out.WriteLine(DeliveryCommands.HandoffLine(handoff).TrimStart());
            if (DeliveryCommands.HeldLine(handoff) is { } held)
                host.Out.WriteLine(held);
        }
        if (report.Pending.Count > 0)
            host.Out.WriteLine("pending: " + string.Join(", ", report.Pending));
        if (report.End is RunEnd.Blocked or RunEnd.NeedsYou)
            host.Out.WriteLine("run `kodemancer status` for the options, then `kodemancer unblock <spec> <task> --option <id>`");
    }

    private static string Redact(string text) => Kodemancer.Core.Permissions.SecretRedactor.Redact(text);
}
