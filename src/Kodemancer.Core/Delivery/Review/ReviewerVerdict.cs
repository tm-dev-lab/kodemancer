namespace Kodemancer.Core.Delivery.Review;

/// <summary>Reviewer's judgement of one acceptance criterion; <c>manual</c> is a human-only check (RPL-048).</summary>
public enum CriterionStatus
{
    Met,
    NotMet,
    Manual,
}

/// <summary>How sure the reviewer is; <c>low</c> never blocks (DLV-053).</summary>
public enum FindingConfidence
{
    High,
    Medium,
    Low,
}

/// <summary>Reviewer's answer for a finding that was open before this review.</summary>
public enum PreviousFindingStatus
{
    Closed,
    StillOpen,
}

/// <summary>A cited file with an optional 1-based line range.</summary>
public sealed record EvidenceRef(string Path, int? StartLine, int? EndLine);

public sealed record CriterionEvidence(string Text, IReadOnlyList<EvidenceRef> Refs);

/// <summary>One criterion by number: the position in the task's <c>## Acceptance Criteria</c>, from 1.</summary>
public sealed record CriterionVerdict(int Id, CriterionStatus Status, CriterionEvidence Evidence);

public sealed record FindingLocation(string Path, int? Line)
{
    public override string ToString() => Line is { } line ? $"{Path}:{line}" : Path;
}

/// <summary>A new finding raised in this review. The id is the reviewer's, unique per task (DLV-054).</summary>
public sealed record VerdictFinding(
    string Id,
    FindingSeverity Severity,
    FindingLocation Location,
    string Description,
    string? FailureScenario,
    string Expected,
    string Recommendation,
    FindingConfidence Confidence);

public sealed record PreviousFindingVerdict(string Id, PreviousFindingStatus Status, string Note);

/// <summary>
/// The reviewer's verdict object (RPL-006 without the arbitration fields, Q10). <c>findings</c> holds only new
/// findings; earlier open ones are answered in <c>previous_findings</c>.
/// </summary>
public sealed record ReviewerVerdict(
    ReviewVerdict Verdict,
    string Summary,
    IReadOnlyList<CriterionVerdict> Criteria,
    IReadOnlyList<VerdictFinding> Findings,
    IReadOnlyList<PreviousFindingVerdict> PreviousFindings,
    bool WeakensChecks,
    string? WeakensChecksDetail,
    bool FlakyAcknowledged);

/// <summary>Stable codes of the verdict contract, next to the shared <see cref="DeliveryCodes"/>.</summary>
public static class VerdictCodes
{
    public const string InvalidJson = "invalid_json";
    public const string EmptyField = "empty_field";
    public const string DuplicateField = "duplicate_field";
    public const string UnknownValue = "unknown_value";
    public const string ApprovedWithHigh = "approved_with_high";
    public const string ApprovedWithOpenFinding = "approved_with_open_finding";
    public const string ChangesRequestedWithoutFindings = "changes_requested_without_findings";
    public const string HighWithoutFailureScenario = "high_without_failure_scenario";
    public const string FindingIdReused = "finding_id_reused";
    public const string CriterionNotMet = "criterion_not_met";
    public const string CriterionMissing = "criterion_missing";
    public const string UnknownCriterion = "unknown_criterion";
    public const string PreviousFindingUnaddressed = "previous_finding_unaddressed";
    public const string UnknownPreviousFinding = "unknown_previous_finding";
    public const string FlakyNotAcknowledged = "flaky_not_acknowledged";

    // Warnings.
    public const string ManualCriterion = "manual_criterion";
    public const string ConvertedToApproved = "converted_to_approved";
    public const string NothingBlocking = "nothing_blocking";
    public const string OpenFindingResolved = "open_finding_resolved";
    public const string WeakensChecksWithoutDetail = "weakens_checks_without_detail";
}
