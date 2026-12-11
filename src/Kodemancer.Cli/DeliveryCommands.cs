using System.Globalization;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Cli;

/// <summary>
/// M2-13 <c>approve</c>, <c>status</c>, <c>receipt</c> and <c>report</c>. Everything printed comes from the state, the
/// spend log and the receipts committed on <c>kodemancer/&lt;spec&gt;</c> (RPL-011: facts only, never a model).
/// </summary>
public static class DeliveryCommands
{
    public static int Approve(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        return Print(host, ApprovalService.Approve(host.Context, cli.Repo!, cli.SpecId!));
    }

    /// <summary>Prints what <c>approve</c> (or a self-approving <c>plan</c>) did, in the order it happened.</summary>
    internal static int Print(CliHost host, ApproveResult result)
    {
        foreach (var w in result.Warnings)
            host.Err.WriteLine($"warning: {w.Code}{(w.TaskId is null ? "" : " [" + w.TaskId + "]")}: {w.Detail}");
        if (result.Committed is { } outcome)
            host.Err.WriteLine($"{outcome.Branch} at {outcome.Tip[..8]}{(outcome.AlreadyApproved ? " (already approved)" : "")}");
        if (result.Error is { } error)
            return Fail(host, error);
        host.Out.WriteLine($"approved {result.SpecId}: {result.TaskCount} task(s); run `kodemancer deliver {result.SpecId}`");
        return ExitCodes.Done;
    }

    /// <summary>Read-only: the state as stored (no reconcile; <c>deliver</c> reconciles), with each waiting task's options (Q12).</summary>
    public static int Status(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        return WithState(cli, host, (main, paths, state) =>
        {
            var planned = SpecFolder.Load(paths, state.SpecId).TryGetValue(out var f) ? f.Tasks.Tasks.ToDictionary(t => t.Id, t => t.Tier) : [];
            host.Out.WriteLine($"spec {state.SpecId}: {state.Status}");
            if (ProjectGate.FindActive(paths).TryGetValue(out var active) && active is not null)
                host.Out.WriteLine($"active feature: {active.SpecId} ({active.Status})");
            foreach (var t in state.Tasks)
            {
                host.Out.WriteLine($"  {t.TaskId}: {t.Status}, attempts {t.Attempts}");
                if (t.Block is { } b)
                    host.Out.WriteLine($"    blocked {b.Code} ({b.Class}): {R(b.Detail)}");
                if (t.Status == DeliveryTaskStatus.NeedsYou && t.NeedsYou.Count > 0)
                {
                    host.Out.WriteLine($"    needs you ({t.NeedsYou[^1].Kind}): {R(t.NeedsYou[^1].Detail)}");
                    // M3-34: requested paths that `allow_files` never grants, each with its code.
                    var offer = ScopeGrants.Offer(t);
                    if (offer.Grantable.Count > 0) // review F-01: --paths makes unblock grant only these, or refuse if the request changed
                        host.Out.WriteLine($"    allow_files grants: {R(string.Join(",", offer.Grantable))} (add --paths {R(string.Join(",", offer.Grantable))} to grant only these)");
                    foreach (var r in offer.Refused)
                        host.Out.WriteLine($"    cannot be allowed: {R(r.Path)} ({r.Code})");
                    // Executor approvals are not asked in the terminal during delivery: widen the allowed list, then continue.
                    if (t.NeedsYou[^1].Kind == NeedsYouKind.PendingApproval)
                        host.Out.WriteLine($"    to allow it, add the command to \"allowed_commands\" in {ProjectPolicy.FileFor(host.Context, main.WorkingDirectory ?? main.OpenedPath) ?? "the project's command settings"}"
                            + " (or approve it once with `kodemancer run ... --repo` and answer \"always\"), then `unblock --option continue`");
                }
                foreach (var o in Unblock.OptionsFor(t, planned.GetValueOrDefault(t.TaskId, TaskTier.Normal)))
                    host.Out.WriteLine($"    --option {o.Id}: {o.Label}");
            }
            if (state.Final is { } final)
            {
                host.Out.WriteLine($"  final verification: {final.Status}: {R(final.Detail)}");
                if (DeliveryRunner.FinalFixConfirmedText(final) is { } confirmed)
                    host.Out.WriteLine($"    {confirmed}");
                if (final.Status == FinalVerificationStatus.FixProposed)
                    foreach (var o in DeliveryRunner.FinalFixOptions)
                        host.Out.WriteLine($"    unblock {state.SpecId} {final.Fix?.Id} --option {o.Id}: {o.Label}");
            }
            if (state.Handoff is { } h)
                host.Out.WriteLine(HandoffLine(h));
            return ExitCodes.Done;
        });
    }

    /// <summary>M2-19: the hand-off outcome as one line, with where to run the command when it did not deliver (only the command in backticks).</summary>
    internal static string HandoffLine(HandoffState h) =>
        $"  delivery to your branch: {h.Code}: {R(h.Detail)}{(h.Command is { } c ? $"; run in {h.RunIn}: `{c}`" : "")}";

    /// <summary>
    /// M3-13: a held feature in plain words (BLUEPRINT §4.1: nothing unproven is integrated): the branch was not changed, why,
    /// and where the work is; null for any other hand-off.
    /// </summary>
    internal static string? HeldLine(HandoffState h) => h.Code switch
    {
        HandoffCodes.HeldNotProven => "Your branch was not changed: the final check did not prove this feature. The work is kept on its own branch;"
            + (h.Command is null ? " bring it in yourself if you want it anyway." : " to put it on your branch anyway, run the command above in that folder."),
        HandoffCodes.HeldNotChecked => "Your branch was not changed: the final check could not run. The work is kept on its own branch; run `kodemancer deliver` again with `--final-verification` to check again"
            + (h.Command is null ? "." : ", or run the command above in that folder to put it on your branch anyway."),
        _ => null,
    };

    /// <summary>Prints the receipt committed with the task's integration (DLV-063); it is already redacted (DLV-048).</summary>
    public static int Receipt(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        return WithRepo(cli, host, (main, paths) =>
        {
            if (!DeliveryIds.IsValid(cli.SpecId!) || !DeliveryIds.IsValid(cli.TaskId!))
                return Fail(host, "invalid spec or task id");
            var bytes = ReadReceipt(main, cli.SpecId!, cli.TaskId!);
            if (bytes is null)
                return Fail(host, $"no receipt for {cli.SpecId}/{cli.TaskId}: no record of execution (the task is not integrated)");
            host.Out.WriteLine(Encoding.UTF8.GetString(bytes));
            // M3-27: the receipt records it; say it plainly too (stderr keeps stdout pure JSON).
            if (Kodemancer.Core.Delivery.Receipt.FromJson(bytes).TryGetValue(out var receipt))
                foreach (var r in receipt.Prices.Where(p => !p.Priced))
                    host.Err.WriteLine(PriceNotes.NoPriceFound(r.Model, r.Connection));
            return ExitCodes.Done;
        });
    }

    /// <summary>The spec report from facts: status, cost from the spend log, receipts, pending items (RPL-011, BLUEPRINT §4 step 5).</summary>
    public static int Report(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        return WithState(cli, host, (main, paths, state) =>
        {
            var spend = SpendLog.Read(paths.SpendFile(state.SpecId)).TryGetValue(out var s) ? s : null;
            var pending = new List<string>();
            host.Out.WriteLine($"# Report: {state.SpecId} ({state.Status})");
            foreach (var t in state.Tasks)
            {
                var receipt = ReadReceipt(main, state.SpecId, t.TaskId) is { } b && Kodemancer.Core.Delivery.Receipt.FromJson(b).TryGetValue(out var r) ? r : null;
                var cost = spend is null ? "unknown" : Usd(spend.ForTask(t.TaskId).Usd);
                host.Out.WriteLine(receipt is null
                    ? $"- {t.TaskId}: {t.Status}; cost {cost}; no record of execution"
                    : $"- {t.TaskId} {receipt.Title}: {t.Status}; cost {cost}; proof {receipt.ProofRuns.Count(p => p.ExitCode == 0)}/{receipt.ProofRuns.Count} passed at {Short(receipt.TestedSha)}; reviewed {Short(receipt.Review.ReviewedSha)} by {receipt.Review.ReviewerModel}; attempts {receipt.Attempts.Count}");
                pending.AddRange((receipt?.Pending ?? []).Select(p => $"{t.TaskId}: {p}"));
                if (t.Status != DeliveryTaskStatus.Done)
                    pending.Add($"{t.TaskId}: not delivered ({t.Status})");
            }
            if (state.Final is { } final)
            {
                host.Out.WriteLine($"Final verification: {final.Status}: {final.Detail}");
                if (DeliveryRunner.FinalFixConfirmedText(final) is { } confirmed)
                    host.Out.WriteLine(confirmed);
                pending.AddRange(final.Unmet.Select(u => "unmet: " + u).Concat(final.Pending.Select(p => "unverified: " + p)));
            }
            if (state.Handoff is { } handoff)
            {
                host.Out.WriteLine(HandoffLine(handoff).TrimStart());
                if (HeldLine(handoff) is { } held)
                    host.Out.WriteLine(held);
            }
            host.Out.WriteLine($"Total cost: {(spend is null ? "unknown (the spend log cannot be read)" : $"{Usd(spend.Spec.Usd)} over {spend.Spec.Calls} model calls")}");
            foreach (var line in PriceLines(paths, state.SpecId, spend))
                host.Out.WriteLine(line);
            host.Out.WriteLine(pending.Count == 0 ? "Pending: none" : "Pending:");
            foreach (var p in pending)
                host.Out.WriteLine("- " + R(p));
            return ExitCodes.Done;
        });
    }

    /// <summary>
    /// M3-27: where the spec's prices came from (the latest record of each model that spent), and a plain
    /// <c>price_unknown</c> line for each model with no price found: its spend shows as $0, never silently.
    /// </summary>
    internal static IEnumerable<string> PriceLines(DeliveryPaths paths, string specId, SpendSummary? spend)
    {
        var all = PriceLog.For(PriceLog.Read(paths.PriceFile(specId)), spend?.PerModel.Keys ?? [], DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        var latest = PriceLog.For(all, spend?.PerModel.Keys ?? [], DateTimeOffset.MaxValue, DateTimeOffset.MaxValue);
        foreach (var source in latest.Where(r => r.Priced).Select(r => r.CatalogDate is { } d ? $"{r.Source}, as of {d.UtcDateTime:yyyy-MM-dd}" : r.Source).Distinct())
            yield return "Prices: " + source;
        // any unpriced record of a model that spent: part of its spend may be $0 (the rule the app shares, M3-13)
        foreach (var r in PriceNotes.Unpriced(paths, specId, spend))
            yield return PriceNotes.Sentence(r);
    }

    internal static byte[]? ReadReceipt(GitRepository main, string spec, string task) =>
        GitRefs.Tip(main, "refs/heads/" + WorktreeLayout.IntegrationBranch(spec)).TryGetValue(out var tip) && tip is not null
        && GitTreeReader.ReadFile(main, tip, $"{DeliveryPaths.FolderName}/specs/{spec}/receipts/{task}.json").TryGetValue(out var bytes)
            ? bytes : null;

    private static int WithState(CliArgs cli, CliHost host, Func<GitRepository, DeliveryPaths, SpecState, int> body) => WithRepo(cli, host, (main, paths) =>
    {
        if (!DeliveryIds.IsValid(cli.SpecId!))
            return Fail(host, $"spec id '{cli.SpecId}' is not valid");
        var loaded = new StateStore(paths).Load(cli.SpecId!);
        if (!loaded.TryGetValue(out var snapshot))
            return Fail(host, loaded.Error.ToString());
        return snapshot.State is { } state ? body(main, paths, state) : Fail(host, $"{cli.SpecId} is not approved yet (no delivery state)");
    });

    internal static int WithRepo(CliArgs cli, CliHost host, Func<GitRepository, DeliveryPaths, int> body)
    {
        var opened = DeliveryRepo.Open(host.Context, cli.Repo!);
        if (!opened.TryGetValue(out var main))
            return Fail(host, opened.Error);
        using (main)
            return body(main, new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath));
    }

    private static string Usd(decimal usd) => usd.ToString("0.0000", CultureInfo.InvariantCulture) + " USD";

    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;

    private static string R(string text) => SecretRedactor.Redact(text);

    /// <summary>
    /// A service error: a binding error is worded like every other command's (names only, never a key); a coded refusal
    /// (M3-24: <c>project_paused</c>, <c>autonomy_consent_missing</c>, <c>autonomy_needs_priced_model</c>...) leads with its code.
    /// </summary>
    internal static int Fail(CliHost host, HostingError error) => Fail(host, error.Binding is { } b ? CliApp.Describe(b)
        : error.Code == HostingError.Invalid ? error.Message : $"{error.Code}: {error.Message}");

    internal static int Fail(CliHost host, string message)
    {
        host.Err.WriteLine("error: " + R(message));
        return ExitCodes.Usage;
    }
}
