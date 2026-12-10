using System.Globalization;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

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
        return WithRepo(cli, host, (main, paths) =>
        {
            if (!SpecFolder.Load(paths, cli.SpecId!).TryGetValue(out var folder))
                return Fail(host, SpecFolder.Load(paths, cli.SpecId!).Error.ToString());
            var check = PlanCheck.Run(folder.Spec, folder.Tasks);
            foreach (var w in check.Warnings)
                host.Err.WriteLine($"warning: {w.Code}{(w.TaskId is null ? "" : " [" + w.TaskId + "]")}: {w.Detail}");
            var problems = folder.Tasks.Problems.Select(p => $"{p.FileName}: {p.Error}").Concat(check.Errors.Select(e => $"{e.Code}: {e.Detail}")).ToList();
            if (problems.Count > 0)
                return Fail(host, "the plan has errors: " + string.Join("; ", problems));
            return Approve(host, main, paths, folder);
        });
    }

    /// <summary>
    /// Commits the plan onto <c>kodemancer/&lt;spec&gt;</c> (M2-05) and writes the approval and each task's hash into the
    /// state (DLV-005). With a state already there (a task revised after <c>unblock --option revise_task</c>), only the hashes
    /// are refreshed and a task parked as <c>external_edit</c> resumes; the branch keeps the first approved copy.
    /// </summary>
    internal static int Approve(CliHost host, GitRepository main, DeliveryPaths paths, SpecFolder folder)
    {
        var spec = folder.SpecId;
        // M2-13 review F-02: the state (and the lock beside it) only ever lands in a git-ignored folder.
        if (paths.EnsureGitIgnore() is { IsSuccess: false } ignore)
            return Fail(host, $"{ignore.Error.Code}: {paths.GitIgnore} cannot be written, so no state is saved: {ignore.Error.Detail}");
        using var held = RunLock.Acquire(paths.LockFile(spec), new SystemProcessProbe()).TryGetValue(out var l) ? l : null;
        if (held is null)
            return Fail(host, $"another kodemancer run holds the lock of {spec}");
        var store = new StateStore(paths);
        if (!store.Load(spec).TryGetValue(out var snapshot))
            return Fail(host, store.Load(spec).Error.ToString());
        var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id : GitIdentity.From(null, null);
        string? baseBranch = null, baseSha = null;
        if (snapshot.State is null)
        {
            if (!GitTreeReader.Head(main).TryGetValue(out var head))
                return Fail(host, "the repository has no commit to build on");
            var files = PlanApproval.Files(spec, folder.SpecBytes, folder.TaskFiles);
            var approved = PlanApproval.Approve(main, spec, head, files, who, DateTimeOffset.UtcNow);
            if (!approved.TryGetValue(out var outcome))
                return Fail(host, $"{approved.Error.Code}: {approved.Error.Detail}");
            host.Err.WriteLine($"{outcome.Branch} at {outcome.Tip[..8]}{(outcome.AlreadyApproved ? " (already approved)" : "")}");
            // M2-19: the user's branch and where it was, for the fast-forward at COMPLETED (null when HEAD is detached). A
            // resumed approval started from the plan commit's parent, whatever HEAD is now.
            var from = outcome.AlreadyApproved && GitBranches.FirstParent(main, outcome.Tip).TryGetValue(out var parent) && parent is not null ? parent : head;
            if (GitBranches.HeadRef(main).TryGetValue(out var headRef) && headRef?.StartsWith("refs/heads/", StringComparison.Ordinal) == true)
                (baseBranch, baseSha) = (headRef["refs/heads/".Length..], from);
        }
        var state = snapshot.State ?? new SpecState { SpecId = spec, Status = SpecStatus.InProgress, BaseBranch = baseBranch, BaseSha = baseSha };
        var tasks = folder.Tasks.Tasks.Select(t => Refresh(state.Tasks.FirstOrDefault(s => s.TaskId == t.Id) ?? new TaskState { TaskId = t.Id }, folder.Hash(t.Id)));
        var next = state with
        {
            Approval = new SpecApproval(DateTimeOffset.UtcNow, who.Name, AtomicFile.Hash(folder.SpecBytes)),
            Tasks = [.. tasks, .. state.Tasks.Where(s => folder.Tasks.Tasks.All(t => t.Id != s.TaskId))],
        };
        var saved = store.Save(next, snapshot.Hash);
        if (!saved.IsSuccess)
            return Fail(host, saved.Error.ToString());
        host.Out.WriteLine($"approved {spec}: {folder.Tasks.Tasks.Count} task(s); run `kodemancer deliver {spec}`");
        return ExitCodes.Done;
    }

    private static TaskState Refresh(TaskState task, string hash)
    {
        var parked = task is { Status: DeliveryTaskStatus.NeedsYou, NeedsYou: [.., { Kind: NeedsYouKind.ExternalEdit }] };
        return task with
        {
            ApprovalHash = hash,
            Status = parked ? task.ResumeStatus ?? DeliveryTaskStatus.Todo : task.Status,
            ResumeStatus = parked ? null : task.ResumeStatus,
        };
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
                    // Executor approvals are not asked in the terminal during delivery: widen the allowed list, then continue.
                    if (t.NeedsYou[^1].Kind == NeedsYouKind.PendingApproval)
                        host.Out.WriteLine($"    to allow it, add the command to \"allowed_commands\" in {RunCommand.PolicyFile(host, main.WorkingDirectory ?? main.OpenedPath) ?? "the project's command settings"}"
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
                host.Out.WriteLine(HandoffLine(handoff).TrimStart());
            host.Out.WriteLine($"Total cost: {(spend is null ? "unknown (the spend log cannot be read)" : $"{Usd(spend.Spec.Usd)} over {spend.Spec.Calls} model calls")}");
            host.Out.WriteLine(pending.Count == 0 ? "Pending: none" : "Pending:");
            foreach (var p in pending)
                host.Out.WriteLine("- " + R(p));
            return ExitCodes.Done;
        });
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
        var opened = DeliveryRepo.Open(host, cli.Repo!);
        if (!opened.TryGetValue(out var main))
            return Fail(host, opened.Error);
        using (main)
            return body(main, new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath));
    }

    private static string Usd(decimal usd) => usd.ToString("0.0000", CultureInfo.InvariantCulture) + " USD";

    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;

    private static string R(string text) => SecretRedactor.Redact(text);

    internal static int Fail(CliHost host, string message)
    {
        host.Err.WriteLine("error: " + R(message));
        return ExitCodes.Usage;
    }
}
