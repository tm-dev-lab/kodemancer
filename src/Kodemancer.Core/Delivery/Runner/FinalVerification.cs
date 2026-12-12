using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M2-18 (O5, DLV-095, RPL-045): once every task is DONE, every task's proof reruns on the integration tip in an app-owned
/// scratch worktree (always removed), then one reviewer pass judges only the spec's global criteria with the evidence check
/// (DLV-055). A first failure proposes one <c>final_fix</c> task, which the mode confirms itself (M2-26; M3-37: Supervised, which left it to the human, left v1); a failure after it completes the
/// spec with the failure reported, never a loop. A verification that cannot run lets completion go ahead with a notice, and the
/// next run tries it again (M3-36: after one more try in the same run). M3-13: either way the base branch is not moved (<see cref="HeldHandoff"/>).
/// Spend is logged against the spec. Results, never exceptions.
/// </summary>
internal sealed partial class FinalVerification(RunnerParts parts, RunState state, SpecDocument spec, IReadOnlyList<RunTask> tasks, IReadOnlyList<string> order,
    CancellationToken ct)
{
    public const string ScratchId = "final-verify";

    private const string Instruction = "Final verification (RPL-045): judge only the spec's global criteria below against the integrated work. "
        + "Judge by available evidence; behavior clearly implemented in code is met; not_met only when absent or contradictory; "
        + "do not require new tests that merely restate code.";

    private readonly List<DeliveryWarning> _warnings = [];

    /// <summary>A cancel during the proof or the review: nothing is saved and the next run verifies again.</summary>
    private bool _cancelled;

    /// <summary>M3-03: the review pass started, so its end is raised (ReviewVerdictGiven, task id null).</summary>
    private bool _reviewed;

    /// <summary>M3-13: the proof as rerun on the tip (the last run of each entry), kept with the verdict.</summary>
    private IReadOnlyList<ProofRun> _proofs = [];

    /// <summary>M3-13: each global criterion as judged, kept with the verdict.</summary>
    private IReadOnlyList<FinalCriterion> _criteria = [];

    /// <summary>Takes the run's Completed report; returns it (with the outcome) or a NeedsYou report for the proposed fix.</summary>
    public async Task<RunReport> RunAsync(RunReport completed)
    {
        var final = state.State.Final;
        if (final?.Status is FinalVerificationStatus.FixProposed)
            return NeedsFix(final, completed);
        // M3-13: a check that could not run holds the work off the base branch, so the next run checks again (no verdict to keep).
        // M3-33: an approved planned fix re-arms the check (FixPlanned) like a confirmed fix task does.
        if (final?.Status is not (null or FinalVerificationStatus.FixConfirmed or FinalVerificationStatus.FixPlanned or FinalVerificationStatus.Unavailable))
            return Report(completed, final!);
        // M3-33: after a planned fix (durable in the state), a failure holds the feature: no automatic fix task is proposed again.
        var fixDelivered = final is { Status: FinalVerificationStatus.FixConfirmed or FinalVerificationStatus.FixPlanned }
            or { Status: FinalVerificationStatus.Unavailable, Fix: not null, ConfirmedBy: not null }
            || state.State.Fixes.Count > 0
            // M3-39: the person's answer changed what was proven; a goal it breaks goes to Plan the fix, never to a fix task made alone.
            || state.State.SameFile is { Stage: SameFileStage.Applied, ChecksAgain: true };
        var (verdict, budget) = await VerifyAsync().ConfigureAwait(false);
        if (RetryAlone(verdict, budget))
            (verdict, budget) = await VerifyAsync().ConfigureAwait(false);
        if (_cancelled || ct.IsCancellationRequested)
        {
            Verdict(RunnerCodes.Cancelled);
            return new RunReport(RunEnd.Cancelled, RunnerCodes.Cancelled, null, "cancelled during the final verification") { Warnings = [.. completed.Warnings, .. _warnings] };
        }
        if (budget is not null)
            return budget with { Warnings = [.. completed.Warnings, .. _warnings] };
        var next = verdict.Status == FinalVerificationStatus.Failed && !fixDelivered ? verdict with { Status = FinalVerificationStatus.FixProposed, Fix = FixFor(verdict) } : verdict;
        if (state.SaveFinal(next) is { } notSaved)
            return new RunReport(RunEnd.Stopped, notSaved.Code, null, notSaved.Detail) { Warnings = [.. completed.Warnings, .. _warnings] };
        Verdict(DeliveryEventCodes.Of(next.Status));
        return next.Status == FinalVerificationStatus.FixProposed ? NeedsFix(next, completed) : Report(completed, next);
    }

    /// <summary>
    /// M3-36 (owner, 2026-12-11): a final check that could not run tries once more by itself, in the same run, before the feature
    /// is held as not checked (M3-13/M3-33 then apply). Never after a cancel, a spending limit reached (the budget is read again
    /// before the second try, so a retry never passes the person's limit) or a cause a second try cannot change. What the first
    /// try gathered is dropped, and its review pass, if it started, gets its coded end first.
    /// </summary>
    private bool RetryAlone(FinalVerificationState verdict, RunReport? budget)
    {
        if (_cancelled || ct.IsCancellationRequested || budget is not null || verdict.Status != FinalVerificationStatus.Unavailable
            || _lastUnavailable is Integration.IntegrationCodes.ScratchIdTaken or Integration.IntegrationCodes.BaseMissing || _retried)
            return false;
        _retried = true;
        Verdict(DeliveryEventCodes.Of(FinalVerificationStatus.Unavailable));
        _reviewed = false;
        (_proofs, _criteria, _tryIt) = ([], [], null);
        _warnings.Add(new DeliveryWarning(RunnerCodes.FinalRetried, "the final check could not run (" + verdict.Detail + "); trying once more"));
        return true;
    }

    private bool _retried;

    /// <summary>The code of the last "could not run" verdict (M3-36: some causes are not tried again).</summary>
    private string? _lastUnavailable;

    /// <summary>Q12-style options for the waiting fix task: confirm it, or complete with the failure reported.</summary>
    public static readonly IReadOnlyList<UnblockOption> FixOptions =
    [
        new("confirm_final_fix", UnblockKind.Continue, "Run the proposed final-fix task, then verify once more"),
        new("complete_with_failure", UnblockKind.Continue, "Complete the spec now with the failure reported; the base branch is not changed"),
    ];

    /// <summary>Applies the answer to a proposed fix (DLV-095): the human's, or the mode's own <c>confirm_final_fix</c> (M2-26).</summary>
    public static Result<FinalVerificationState, DeliveryError> Confirm(FinalVerificationState? final, string optionId,
        FinalFixConfirmedBy by = FinalFixConfirmedBy.Human, AutonomyMode? mode = null)
    {
        if (final is not { Status: FinalVerificationStatus.FixProposed, Fix: not null })
            return new DeliveryError(RunnerCodes.NotWaiting, "no final-fix task waits for confirmation");
        return optionId switch
        {
            "confirm_final_fix" => final with { Status = FinalVerificationStatus.FixConfirmed, ConfirmedBy = by, ConfirmedMode = by == FinalFixConfirmedBy.Mode ? mode : null },
            "complete_with_failure" => final with { Status = FinalVerificationStatus.Failed, Detail = final.Detail + " (the human declined the fix task)" },
            _ => new DeliveryError(RunnerCodes.UnknownOption, $"option '{optionId}' is not one of: {string.Join(", ", FixOptions.Select(o => o.Id))}"),
        };
    }

    /// <summary>M2-26: the line <c>status</c>, <c>report</c> and the run outcome show for a confirmed fix task; null otherwise.</summary>
    public static string? ConfirmedText(FinalVerificationState final) => final is { Fix: { } fix, ConfirmedBy: { } by }
        ? $"the final-fix task {fix.Id} was confirmed {(by == FinalFixConfirmedBy.Mode ? $"automatically by {(final.ConfirmedMode is { } m ? m.ToString() : "the run's")} mode" : "by you")}"
        : null;

    /// <summary>M3-22h: when this try of the check started (the run's clock), saved with the verdict ("Took 3:41").</summary>
    private DateTimeOffset? _startedAt;

    private int _tries;

    private async Task<(FinalVerificationState Verdict, RunReport? Budget)> VerifyAsync()
    {
        _startedAt = parts.Options.Clock();
        parts.Events.Publish(new FinalCheckStarted(state.SpecId, _startedAt.Value, ++_tries));
        var spend = SpendLog.Read(parts.Paths.SpendFile(state.SpecId));
        if (!spend.TryGetValue(out var spent))
            return (Unavailable(spend.Error.Code, spend.Error.Detail), null);
        if (SpendCaps.Reached(parts.Options.SpecBudget, spent.Spec))
            return (null!, new RunReport(RunEnd.NeedsYou, RunnerCodes.SpecBudget, null, $"spent {spent.Spec.Usd} USD on the spec; the final verification waits")
            { Wait = NeedsYouKind.Budget });
        var tip = GitRefs.Tip(parts.Main, "refs/heads/" + WorktreeLayout.IntegrationBranch(state.SpecId));
        if (!tip.TryGetValue(out var sha) || sha is null)
            return (Unavailable(tip.IsSuccess ? Integration.IntegrationCodes.BaseMissing : tip.Error.Code, "the integration branch cannot be read"), null);
        if (state.State.Tasks.Any(t => string.Equals(t.TaskId, ScratchId, StringComparison.OrdinalIgnoreCase)))
            return (Unavailable(Integration.IntegrationCodes.ScratchIdTaken, $"task id '{ScratchId}' is reserved for the final verification"), null);
        if (TaskWorktrees.RemoveScratch(parts.Main, parts.Layout, state.SpecId, ScratchId) is { IsSuccess: false } stale)
            return (Unavailable(stale.Error.Code, stale.Error.ToString()), null);
        var created = TaskWorktrees.CreateOrAttach(parts.Main, parts.Layout, state.SpecId, ScratchId, sha, parts.Identity);
        if (!created.TryGetValue(out var scratch))
            return (Unavailable(created.Error.Code, created.Error.ToString()), null);
        try
        {
            var scratchTip = GitRefs.Tip(parts.Main, "refs/heads/" + scratch.Branch);
            if (scratch.Attached || !scratchTip.IsSuccess || scratchTip.Value != sha)
                return (Unavailable(Integration.IntegrationCodes.ScratchMismatch, "the scratch worktree is not on the integration tip"), null);
            return (await JudgeAsync(scratch.Path, sha, SpendCaps.Remaining(null, parts.Options.SpecBudget, spent, ScratchId)).ConfigureAwait(false), null);
        }
        finally
        {
            if (TaskWorktrees.RemoveScratch(parts.Main, parts.Layout, state.SpecId, ScratchId) is { IsSuccess: false } left)
                _warnings.Add(new DeliveryWarning(Integration.IntegrationCodes.ScratchCleanupFailed, left.Error.ToString()));
        }
    }

    private async Task<FinalVerificationState> JudgeAsync(string worktree, string tip, Agents.RunBudget? budget)
    {
        var proof = tasks.SelectMany(t => t.Task.Proof).Distinct(StringComparer.Ordinal).ToList();
        // M3-22a: the scratch checkout of the tip has no dependencies; every task's approved setup prepares it first.
        var setup = tasks.SelectMany(t => t.Task.Setup).Distinct(StringComparer.Ordinal).ToList();
        var inputs = tasks.SelectMany(t => t.Task.SetupInputs).Distinct(StringComparer.Ordinal).ToList();
        var setupRan = false;
        if (setup.Count > 0 && Setup.TaskSetup.InputsKey(worktree, inputs) is not null)
        {
            var prepared = await Setup.TaskSetup.RunAsync(parts.Proof, setup, worktree, tip, parts.Options.Clock(), ct).ConfigureAwait(false);
            _cancelled = ct.IsCancellationRequested || prepared is { IsSuccess: false, Error.Code: ProofCodes.Cancelled };
            if (_cancelled)
                return Unavailable(ProofCodes.Cancelled, "cancelled");
            if (!prepared.TryGetValue(out var ready))
                return Unavailable(Setup.SetupCodes.Failed, prepared.Error.Detail);
            if (ready.Status != Setup.SetupStatus.Passed)
                return Unavailable(Setup.TaskSetup.Block(ready).Code, Setup.TaskSetup.Block(ready).Detail);
            setupRan = true;
        }
        // M3-22h: the clean copy counts as ready once it is prepared (its setup ran), so the Board's first step covers both.
        parts.Events.Publish(new FinalCopyReady(state.SpecId));
        var run = await parts.Proof.RunAsync(proof, worktree, tip, rerunAvailable: true, TaskRun.ProgressTo(parts.Events, state.SpecId, null), ct)
            .ConfigureAwait(false);
        _cancelled = ct.IsCancellationRequested || run is { IsSuccess: false, Error.Code: ProofCodes.Cancelled };
        if (_cancelled)
            return Unavailable(ProofCodes.Cancelled, "cancelled"); // discarded by RunAsync, never saved
        if (!run.TryGetValue(out var evidence))
            return Unavailable(run.Error.Code, run.Error.Detail);
        // M3-13: the rerun table; the runs are redacted already (DLV-048), a rerun replaces the run it repeats.
        _proofs = evidence.Runs.GroupBy(r => r.Index).OrderBy(g => g.Key).Select(g => g.Last().Run).ToList();
        if (evidence.Status == ProofStatus.Failed)
        {
            var failed = evidence.Failure is { } f && f.EntryIndex < proof.Count ? proof[f.EntryIndex] : "a proof command";
            return Result(FinalVerificationStatus.Failed, $"the proof failed on the integration tip: {failed}",
                [$"Every proof command passes on the integrated work, including `{failed}`"], []);
        }
        if (!evidence.Passed)
            return Unavailable(Integration.IntegrationCodes.BaseTestsNotRun, evidence.Problem?.ToString() ?? $"the proof could not run ({evidence.Status})");
        // M3-22i: on the same clean copy, after its proofs passed; no AI call. The setup counts only when it ran (and passed) here.
        ConfirmTryIt(worktree, setupRan ? [.. setup, .. proof] : proof);

        var criteria = spec.GlobalCriteria.Select(c => c.Text).ToList();
        var doc = new TaskDocument(ScratchId, "Final verification of spec " + spec.Id, [], ["**"], TaskTier.Complex, [], proof, [], Instruction, criteria, []);
        var baseSha = order.Select(id => state.Task(id).BaseSha).FirstOrDefault(b => b is not null) ?? tip;
        parts.Events.Publish(new ReviewStarted(state.SpecId, null, 0, Binding.Tier.Deep));
        _reviewed = true;
        // M3-22k: the final check judges the whole feature, so it gets the feature's reviewer skills (distinct, bounded by the facts).
        // One that is not the approved text (DLV-005) is left out and said, never used silently.
        var skills = tasks.SelectMany(t => t.Skills).Where(s => s.Role == Skills.SkillRole.Reviewer).DistinctBy(s => s.Name).ToList();
        foreach (var drifted in skills.Where(s => Skills.SkillPlan.Drift(state.State.SkillHashes, [], [s]) is not null).ToList())
        {
            skills.Remove(drifted);
            _warnings.Add(new DeliveryWarning(DeliveryCodes.ExternalEdit, $"the reviewer skill `{drifted.Name}` is not the approved text; the final check ran without it"));
        }
        var review = await parts.Reviewer.RunAsync(new ReviewRequest(doc, [], worktree, baseSha, evidence, null, [], Binding.Tier.Deep, budget) { Skills = skills }, ct)
            .ConfigureAwait(false);
        RecordSpend(review);
        _cancelled = ct.IsCancellationRequested;
        string Text(int id) => id >= 1 && id <= criteria.Count ? $"{spec.GlobalCriteria[id - 1].Ref}: {criteria[id - 1]}" : $"criterion {id}";
        var pending = review.UnverifiedCriteria.Select(Text).ToList();
        if (review.Status == ReviewSessionStatus.Failed || (review.Status == ReviewSessionStatus.Reviewed && review.Outcome is null))
            return Unavailable((review.Errors.Count > 0 ? review.Errors[0].Code : RunnerCodes.ReviewFailed), string.Join("; ", review.Errors.Select(e => e.Detail)));
        // DLV-055: still-invalid evidence is unverified: not met, not blocking, recorded as pending.
        // Passed only when every global criterion is judged met or unverified, or the effective verdict is APPROVED; an unjudged one is unmet.
        var unmet = Enumerable.Range(1, criteria.Count).Where(id => !review.MetCriteria.Contains(id) && !review.UnverifiedCriteria.Contains(id)).Select(Text).ToList();
        _criteria = Judged(review);
        if (review.Approved || unmet.Count == 0)
            return Result(FinalVerificationStatus.Passed, "every global criterion is met on the integrated work", [], pending);
        if (unmet.Count == 0)
            unmet = review.Outcome?.Blocking.Select(b => $"{b.Description} Expected: {b.Expected}").ToList() ?? [];
        return Result(FinalVerificationStatus.Failed, $"{unmet.Count} global criteria not met", unmet, pending);
    }

    /// <summary>
    /// M3-13: every global criterion with the verdict the counting above gave it (unverified, met, else not met) and the
    /// reviewer's own words for it; unverified evidence is not shown, since the app found it does not hold (DLV-055).
    /// </summary>
    private List<FinalCriterion> Judged(ReviewSessionResult review) =>
        spec.GlobalCriteria.Select((c, i) =>
        {
            var id = i + 1;
            // An approved verdict passes the check (see the counting above): what it did not mark unverified counts as met.
            var status = review.UnverifiedCriteria.Contains(id) ? FinalCriterionStatus.Unverified
                : review.MetCriteria.Contains(id) || review.Approved ? FinalCriterionStatus.Met : FinalCriterionStatus.NotMet;
            var words = status == FinalCriterionStatus.Unverified ? null : review.Judged.FirstOrDefault(k => k.Id == id)?.Evidence.Text;
            return new FinalCriterion(c.Ref, Redact(c.Text), status, string.IsNullOrWhiteSpace(words) ? null : Redact(words));
        }).ToList();

    /// <summary>DLV-095: kind <c>final_fix</c>, the next id, union of scopes, the unmet criteria; it depends on every task so it runs last.</summary>
    private FinalFixTask FixFor(FinalVerificationState failed)
    {
        var docs = tasks.Select(t => t.Task).ToList();
        return new FinalFixTask(NextId(docs.Select(d => d.Id).ToList()), docs.Max(d => d.Tier), [.. order],
            docs.SelectMany(d => d.Scope).Distinct(StringComparer.Ordinal).ToList(),
            docs.SelectMany(d => d.Proof).Distinct(StringComparer.Ordinal).ToList(), failed.Unmet);
    }

    /// <summary>The highest numbered id plus one, keeping its prefix and width (T07 → T08); <c>FIX</c> when no id is numbered.</summary>
    internal static string NextId(IReadOnlyList<string> ids)
    {
        var numbered = ids.Select(id => Regex.Match(id, @"^(.*?)(\d+)$")).Where(m => m.Success)
            .OrderByDescending(m => long.TryParse(m.Groups[2].Value, out var n) ? n : 0).FirstOrDefault();
        var next = numbered is null ? "FIX"
            : numbered.Groups[1].Value + ((long.TryParse(numbered.Groups[2].Value, out var n) ? n : 0) + 1).ToString(new string('0', numbered.Groups[2].Length), System.Globalization.CultureInfo.InvariantCulture);
        while (ids.Contains(next, StringComparer.OrdinalIgnoreCase) || !DeliveryIds.IsValid(next))
            next = "FIX-" + next;
        return next.Length <= DeliveryIds.MaxLength ? next : "FIX";
    }

    private void RecordSpend(ReviewSessionResult review)
    {
        if (review.ReviewerModel is null)
            return;
        var entry = new SpendEntry(parts.Options.Clock(), state.SpecId, null, "final_verification", "", review.ReviewerModel, review.Usage.PromptTokens,
            review.Usage.CompletionTokens, review.Cost.Amount);
        if (SpendLog.Append(parts.Paths.SpendFile(state.SpecId), entry) is { IsSuccess: false } failed)
            _warnings.Add(new DeliveryWarning(failed.Error.Code, "final verification spend not recorded: " + failed.Error.Detail));
        else
            parts.Events.Publish(SpendAppended.From(entry));
    }

    /// <summary>M3-03: the review pass's coded end (the saved final status, or cancelled), only when it started.</summary>
    private void Verdict(string code)
    {
        if (_reviewed)
            parts.Events.Publish(new ReviewVerdictGiven(state.SpecId, null, code, []));
    }

    private RunReport NeedsFix(FinalVerificationState final, RunReport completed) =>
        new(RunEnd.NeedsYou, RunnerCodes.FinalFixProposed, final.Fix?.Id,
            $"final verification failed ({final.Detail}); confirm the final-fix task or complete with the failure: {string.Join(", ", FixOptions.Select(o => o.Id))}")
        { Warnings = [.. completed.Warnings, .. _warnings] };

    private RunReport Report(RunReport completed, FinalVerificationState final)
    {
        var code = final.Status switch
        {
            FinalVerificationStatus.Passed => RunnerCodes.FinalPassed,
            FinalVerificationStatus.Failed => RunnerCodes.FinalFailed,
            _ => RunnerCodes.FinalUnavailable,
        };
        var notes = final.Status == FinalVerificationStatus.Passed ? [] : new[] { new DeliveryWarning(code, final.Detail) };
        var unmet = final.Unmet.Count > 0 ? "; unmet: " + string.Join(" | ", final.Unmet) : "";
        var pending = final.Pending.Count > 0 ? "; unverified: " + string.Join(" | ", final.Pending) : "";
        var confirmed = ConfirmedText(final) is { } c ? "; " + c : "";
        return completed with { Code = code, Detail = $"{completed.Detail}; final verification {final.Status}: {final.Detail}{unmet}{pending}{confirmed}", Warnings = [.. completed.Warnings, .. _warnings, .. notes] };
    }

    /// <summary>DLV-048: every stored or reported text (reviewer findings, proof commands) is redacted fail-closed.</summary>
    private static string Redact(string text) => ProofRunner.RedactOrWithhold(Permissions.SecretRedactor.Redact, text);

    private FinalVerificationState Unavailable(string code, string detail)
    {
        _lastUnavailable = code;
        return Result(FinalVerificationStatus.Unavailable, $"{code}: {detail}", [], []);
    }

    private FinalVerificationState Result(FinalVerificationStatus status, string detail, IReadOnlyList<string> unmet, IReadOnlyList<string> pending) =>
        new(status, Redact(detail), unmet.Select(Redact).ToList(), pending.Select(Redact).ToList(), parts.Options.Clock())
        {
            Fix = state.State.Final?.Fix, ConfirmedBy = state.State.Final?.ConfirmedBy, ConfirmedMode = state.State.Final?.ConfirmedMode,
            Proofs = _proofs, Criteria = _criteria, StartedAt = _startedAt, TryIt = _tryIt,
        };
}
