using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>Facts the app holds about the review, never taken from the reviewer.</summary>
/// <param name="TaskCriteria">The task's acceptance criteria in order; criterion id N is item N (from 1).</param>
/// <param name="KnownFindings">Every finding of the task so far, open and resolved (DLV-054 registry).</param>
/// <param name="ChangedFiles">Files changed by the reviewed diff, repo-relative.</param>
/// <param name="EvidenceHadFlakyPass">The proof passed only on a rerun (Q14).</param>
public sealed record ReviewContext(
    IReadOnlyList<string> TaskCriteria,
    IReadOnlyList<Finding> KnownFindings,
    IReadOnlyCollection<string> ChangedFiles,
    bool EvidenceHadFlakyPass);

/// <summary>What the app does with a valid verdict.</summary>
/// <param name="Blocking">Findings the executor must fix; empty when the effective verdict is APPROVED.</param>
/// <param name="Observations">Recorded, never blocking: LOW severity or a low-confidence MEDIUM (DLV-053), a MEDIUM outside the diff (Q14), or any finding attached to an APPROVED.</param>
/// <param name="UpdatedFindings">The task's finding registry after this review, by id.</param>
/// <param name="EscalateWeakenedChecks">The reviewer says the work removes or weakens existing tests or checks (BLUEPRINT §4.1).</param>
public sealed record ReviewOutcome(
    ReviewVerdict EffectiveVerdict,
    IReadOnlyList<Finding> Blocking,
    IReadOnlyList<VerdictFinding> Observations,
    IReadOnlyList<Finding> UpdatedFindings,
    bool EscalateWeakenedChecks,
    IReadOnlyList<DeliveryWarning> Warnings);

/// <summary>
/// The verdict contract (DLV-051..053, RPL-006, RPL-044, RPL-048): validation returns every coded error for the one
/// repair (RPL-005); a valid verdict becomes a <see cref="ReviewOutcome"/>. Pure: no I/O.
/// Finding ids: the reviewer names new findings (e.g. <c>F-04</c>); an id already in the task's registry, open or
/// resolved, is rejected (<c>finding_id_reused</c>), so ids stay unique per task and are never renumbered.
/// </summary>
public static class ReviewContract
{
    public const string ManualPrefix = "(manual)";

    /// <summary>Parse then evaluate; errors of either step feed <see cref="VerdictRepair.Request"/>.</summary>
    public static Result<ReviewOutcome, IReadOnlyList<DeliveryError>> Review(string json, ReviewContext context)
    {
        var parsed = VerdictParser.Parse(json);
        return parsed.TryGetValue(out var verdict) ? Evaluate(verdict, context) : Fail(parsed.Error);
    }

    public static Result<ReviewOutcome, IReadOnlyList<DeliveryError>> Evaluate(ReviewerVerdict v, ReviewContext context)
    {
        var errors = Validate(v, context);
        return errors.Count > 0 ? Fail(errors) : Result.Ok<ReviewOutcome, IReadOnlyList<DeliveryError>>(Decide(v, context));
    }

    public static IReadOnlyList<DeliveryError> Validate(ReviewerVerdict v, ReviewContext context)
    {
        var errors = new List<DeliveryError>();
        var approved = v.Verdict == ReviewVerdict.Approved;
        var open = context.KnownFindings.Where(f => f.Status == FindingStatus.Open).ToList();
        var stillOpen = StillOpen(v, open);

        foreach (var id in Duplicates(v.Findings.Select(f => f.Id)))
        {
            errors.Add(new(DeliveryCodes.DuplicateId, $"finding id '{id}' is used more than once (DLV-051)"));
        }
        foreach (var f in v.Findings.Where(f => context.KnownFindings.Any(k => SameId(k.Id, f.Id))))
        {
            errors.Add(new(VerdictCodes.FindingIdReused, $"finding id '{f.Id}' already exists for this task; answer it in previous_findings or pick a new id (DLV-054)"));
        }
        foreach (var f in v.Findings.Where(f => f.Severity == FindingSeverity.High && string.IsNullOrWhiteSpace(f.FailureScenario)))
        {
            errors.Add(new(VerdictCodes.HighWithoutFailureScenario, $"HIGH finding '{f.Id}' needs a failure_scenario (DLV-051)"));
        }
        if (approved && v.Findings.Any(f => f.Severity == FindingSeverity.High))
        {
            errors.Add(new(VerdictCodes.ApprovedWithHigh, "APPROVED cannot carry a HIGH finding (DLV-051)"));
        }
        foreach (var f in stillOpen.Where(f => approved && f.Severity != FindingSeverity.Low))
        {
            errors.Add(new(VerdictCodes.ApprovedWithOpenFinding, $"APPROVED while finding '{f.Id}' ({f.Severity}) is still open; close it or request changes (DLV-051)"));
        }
        if (!approved && v.Findings.Count == 0 && stillOpen.Count == 0)
        {
            errors.Add(new(VerdictCodes.ChangesRequestedWithoutFindings, "CHANGES_REQUESTED needs at least one finding (DLV-051)"));
        }

        foreach (var id in Duplicates(v.PreviousFindings.Select(p => p.Id)))
        {
            errors.Add(new(DeliveryCodes.DuplicateId, $"previous finding '{id}' is answered more than once"));
        }
        foreach (var p in v.PreviousFindings.Where(p => !open.Any(o => SameId(o.Id, p.Id))))
        {
            errors.Add(new(VerdictCodes.UnknownPreviousFinding, $"previous finding '{p.Id}' is not an open finding of this task"));
        }
        foreach (var o in open.Where(o => !v.PreviousFindings.Any(p => SameId(o.Id, p.Id))))
        {
            errors.Add(new(VerdictCodes.PreviousFindingUnaddressed, $"open finding '{o.Id}' must be answered closed or still_open in previous_findings"));
        }

        foreach (var n in Duplicates(v.Criteria.Select(c => c.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))))
        {
            errors.Add(new(DeliveryCodes.DuplicateId, $"criterion {n} is judged more than once"));
        }
        foreach (var c in v.Criteria.Where(c => c.Id < 1 || c.Id > context.TaskCriteria.Count))
        {
            errors.Add(new(VerdictCodes.UnknownCriterion, $"criterion {c.Id} is not in the task (it has {context.TaskCriteria.Count})"));
        }
        if (approved)
        {
            errors.AddRange(ApprovalErrors(v, context));
        }
        return errors;
    }

    /// <summary>Classifies findings, settles the effective verdict and updates the registry. Assumes a valid verdict.</summary>
    private static ReviewOutcome Decide(ReviewerVerdict v, ReviewContext context)
    {
        var warnings = new List<DeliveryWarning>();
        var open = context.KnownFindings.Where(f => f.Status == FindingStatus.Open).ToList();
        var stillOpen = StillOpen(v, open);
        var changed = context.ChangedFiles.Select(Normalize).ToList();
        var reviewerBlocks = v.Verdict == ReviewVerdict.ChangesRequested;

        // Under CHANGES_REQUESTED a HIGH always blocks, at any confidence and anywhere (DLV-056: HIGH is never demoted).
        // A MEDIUM blocks unless low confidence (DLV-053) or outside the diff (Q14's one demotion); LOW never blocks.
        // Nothing blocks under APPROVED (DLV-053). A still-open finding blocks at its stored severity.
        bool Blocks(VerdictFinding f) =>
            reviewerBlocks
            && (f.Severity == FindingSeverity.High
                || (f.Severity == FindingSeverity.Medium && f.Confidence != FindingConfidence.Low && !OutsideDiff(f.Location.Path, changed)));
        var newBlocking = v.Findings.Where(Blocks).Select(f => ToFinding(f, FindingStatus.Open)).ToList();
        var blocking = stillOpen.Where(f => reviewerBlocks && f.Severity != FindingSeverity.Low).Concat(newBlocking).ToList();
        var observations = v.Findings.Where(f => !Blocks(f)).ToList();

        foreach (var c in v.Criteria.Where(c => IsManual(context, c)))
        {
            warnings.Add(new(VerdictCodes.ManualCriterion, $"criterion {c.Id} needs a manual check (RPL-048)"));
        }

        var effective = v.Verdict;
        if (reviewerBlocks && blocking.Count == 0)
        {
            // DLV-053: nothing left blocks, so APPROVED, but only when the approval rules hold too (DLV-052, Q14).
            var approvable = !ApprovalErrors(v, context).Any();
            effective = approvable ? ReviewVerdict.Approved : ReviewVerdict.ChangesRequested;
            warnings.Add(approvable
                ? new(VerdictCodes.ConvertedToApproved, "CHANGES_REQUESTED had only non-blocking findings; converted to APPROVED (DLV-053)")
                : new(VerdictCodes.NothingBlocking, "CHANGES_REQUESTED has no blocking finding, but approval rules fail (criteria or flaky); kept"));
        }

        foreach (var f in stillOpen.Where(_ => effective == ReviewVerdict.Approved))
        {
            warnings.Add(new(VerdictCodes.OpenFindingResolved, $"still-open LOW finding '{f.Id}' resolved by the approval (DLV-053, DLV-054)"));
        }

        if (v.WeakensChecks && string.IsNullOrWhiteSpace(v.WeakensChecksDetail))
        {
            warnings.Add(new(VerdictCodes.WeakensChecksWithoutDetail, "weakens_checks is true without weakens_checks_detail"));
        }

        // DLV-054: closed ones resolve, still-open ones stay, approval resolves every open one. Observations are kept with
        // their own status so a later review cannot reuse their ids (finding_id_reused).
        var keepOpen = effective == ReviewVerdict.ChangesRequested;
        var updated = context.KnownFindings
            .Select(f => f.Status == FindingStatus.Open && !(keepOpen && stillOpen.Contains(f)) ? f with { Status = FindingStatus.Resolved } : f)
            .Concat(keepOpen ? newBlocking : [])
            .Concat(observations.Select(f => ToFinding(f, FindingStatus.Observation)))
            .ToList();

        return new(
            effective,
            effective == ReviewVerdict.Approved ? [] : blocking,
            observations,
            updated,
            v.WeakensChecks,
            warnings);
    }

    /// <summary>Rules an approval needs beyond the findings: every criterion judged and every non-manual one met, flaky acknowledged.</summary>
    private static IEnumerable<DeliveryError> ApprovalErrors(ReviewerVerdict v, ReviewContext context)
    {
        for (var n = 1; n <= context.TaskCriteria.Count; n++)
        {
            var judged = v.Criteria.FirstOrDefault(c => c.Id == n);
            if (judged is null)
            {
                yield return new(VerdictCodes.CriterionMissing, $"APPROVED must judge every criterion; {n} is missing (DLV-052, RPL-044)");
            }
            else if (judged.Status != CriterionStatus.Met && !IsManual(context, judged))
            {
                yield return new(VerdictCodes.CriterionNotMet, $"APPROVED with criterion {n} not met (DLV-052, RPL-048: only manual criteria may stay unmet)");
            }
        }
        if (context.EvidenceHadFlakyPass && !v.FlakyAcknowledged)
        {
            yield return new(VerdictCodes.FlakyNotAcknowledged, "the proof passed only on a rerun (flaky); APPROVED needs flaky_acknowledged: true (Q14)");
        }
    }

    private static List<Finding> StillOpen(ReviewerVerdict v, List<Finding> open) =>
        open.Where(o => v.PreviousFindings.Any(p => p.Status == PreviousFindingStatus.StillOpen && SameId(o.Id, p.Id))).ToList();

    private static bool IsManual(ReviewContext context, CriterionVerdict c) =>
        c.Status == CriterionStatus.Manual
        || (c.Id >= 1 && c.Id <= context.TaskCriteria.Count
            && context.TaskCriteria[c.Id - 1].TrimStart().StartsWith(ManualPrefix, StringComparison.OrdinalIgnoreCase));

    private static Finding ToFinding(VerdictFinding f, FindingStatus status) =>
        new(f.Id, f.Severity, f.Location.ToString(), f.Description, f.Expected, f.Recommendation, status);

    /// <summary>
    /// Q14's one demotion fails closed: outside only when the diff is known, the cited path is plain (not blank, no
    /// glob, no <c>..</c>, no <c>:</c> past a drive letter) and no changed file matches it by suffix in either direction
    /// on segment boundaries (DLV-055 suffix matching), ignoring case as Windows paths do.
    /// </summary>
    private static bool OutsideDiff(string path, List<string> changed)
    {
        var cited = Normalize(path);
        var ambiguous = cited.Length == 0 || cited.IndexOfAny(['*', '?']) >= 0 || (cited.Length > 2 && cited.IndexOf(':', 2) >= 0) || cited.Split('/').Contains("..");
        return changed.Count > 0 && !ambiguous && !changed.Any(c => EndsWithSegments(c, cited) || EndsWithSegments(cited, c));
    }

    private static bool EndsWithSegments(string full, string tail) =>
        tail.Length > 0 && (full.Equals(tail, StringComparison.OrdinalIgnoreCase) || full.EndsWith("/" + tail, StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string path)
    {
        var p = path.Trim().Replace('\\', '/').TrimEnd('/');
        while (p.StartsWith("./", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        return p;
    }

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Duplicates(IEnumerable<string> ids) =>
        ids.GroupBy(i => i, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);

    private static Result<ReviewOutcome, IReadOnlyList<DeliveryError>> Fail(IReadOnlyList<DeliveryError> errors) =>
        Result.Fail<ReviewOutcome, IReadOnlyList<DeliveryError>>(errors);
}
