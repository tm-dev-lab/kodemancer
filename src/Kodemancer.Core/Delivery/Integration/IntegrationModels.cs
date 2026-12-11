using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Integration;

/// <summary>
/// Runs a task's proof list in a worktree on <c>sha</c>; production wraps <see cref="ProofRunner.RunAsync"/>. The integration
/// service never passes a cancellable token through it (DLV-068).
/// </summary>
public delegate Task<Result<ProofEvidence, DeliveryError>> IntegrationProof(IReadOnlyList<string> proof, string worktree, string sha);

/// <summary>
/// What the receipt builder learns before the receipt enters the candidate's tree: whether the tested evidence was reused
/// (DLV-062, the receipt's <see cref="Receipt.EvidenceReusedAtIntegration"/>) and the evidence that stands (the tested run
/// when reused, else the base run on the candidate). The integration SHA is never in it (it comes from Git).
/// </summary>
public sealed record IntegrationFacts(bool EvidenceReused, ProofEvidence Evidence);

/// <summary>
/// One task to integrate. The receipt is an input (its content belongs to later tasks): <see cref="ReceiptPath"/> is a
/// <c>/</c>-separated path under <c>.kodemancer/</c> (never <c>state/</c> or <c>logs/</c>), and <see cref="BuildReceipt"/>
/// returns its bytes once the evidence question is settled, so the reuse flag in it is true (DLV-090).
/// </summary>
public sealed record IntegrationRequest
{
    public required string SpecId { get; init; }

    public required string TaskId { get; init; }

    /// <summary>One line; the commit subject is <c>feat(&lt;spec&gt;): &lt;task&gt; - &lt;title&gt;</c> (DLV-063).</summary>
    public required string Title { get; init; }

    /// <summary>The task's proof list as approved; its hash must match the tested evidence for reuse (DLV-031).</summary>
    public required IReadOnlyList<string> Proof { get; init; }

    /// <summary>M3-22a: the task's setup commands, run before the proof in the scratch checkout (a fresh one has no dependencies).</summary>
    public IReadOnlyList<string> Setup { get; init; } = [];

    /// <summary>M3-22a: the files the setup reads; none present skips it.</summary>
    public IReadOnlyList<string> SetupInputs { get; init; } = [];

    /// <summary>The app's proof run on the reviewed SHA; null (for example after a restart) means the proof reruns on the candidate.</summary>
    public ProofEvidence? TestedEvidence { get; init; }

    public required string ReceiptPath { get; init; }

    public required Func<IntegrationFacts, byte[]> BuildReceipt { get; init; }

    /// <summary>M3-03: told with the whole state after each durable write of this call (the runner raises its events); must not throw.</summary>
    public Action<SpecState>? Saved { get; init; }
}

public sealed record IntegrationOptions
{
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>Test seam: called with each <see cref="IntegrationCrashPoints"/> name; a test throws to simulate a kill there.</summary>
    public Action<string>? CrashPoint { get; init; }
}

/// <summary>Named points between durable steps where a kill must be resumable (M2-12 and M2-14 enumerate them).</summary>
public static class IntegrationCrashPoints
{
    public const string AfterIntegratingPersisted = "after_integrating_persisted";
    public const string AfterCandidate = "after_candidate";
    public const string AfterBaseProof = "after_base_proof";
    public const string AfterRefAdvanced = "after_ref_advanced";
    public const string AfterDonePersisted = "after_done_persisted";

    public static readonly IReadOnlyList<string> All =
        [AfterIntegratingPersisted, AfterCandidate, AfterBaseProof, AfterRefAdvanced, AfterDonePersisted];
}

/// <summary>The task is DONE: its integration commit is on the integration branch.</summary>
/// <param name="CommitSha">The integration commit (from Git).</param>
/// <param name="EvidenceReused">DLV-062: the tree matched the tested one, no base run.</param>
/// <param name="BaseEvidence">The base run on the candidate when the proof reran; null when reused or when resumed after the advance.</param>
/// <param name="Resumed">The commit was already there (a run killed after the advance): no second commit was made.</param>
/// <param name="Warnings">DLV-027: cleanup problems after DONE; they never undo it.</param>
public sealed record IntegrationDone(string CommitSha, bool EvidenceReused, ProofEvidence? BaseEvidence, bool Resumed,
    IReadOnlyList<DeliveryWarning> Warnings);

/// <summary>
/// Integration did not finish. <see cref="StatusAfter"/> is the task's persisted status now: unchanged for a refusal,
/// <c>InReview</c> after a stale review, <c>Blocked</c> with <see cref="Code"/> as the block code, or <c>Integrating</c>
/// for a retryable stop (moved tip, held lock, I/O) that the next call resumes.
/// </summary>
public sealed record IntegrationError(string Code, string Detail, DeliveryTaskStatus? StatusAfter, ProofEvidence? Evidence = null)
{
    public override string ToString() => $"{Code}: {Detail}";
}

/// <summary>Stable codes of <see cref="IntegrationError"/> and of the cleanup warnings (plus Git and delivery codes passed through).</summary>
public static class IntegrationCodes
{
    public const string TaskNotFound = "task_not_found";

    /// <summary>DLV-066: status is not APPROVED or INTEGRATING (or DONE whose commit Git does not have: the reconciler's case).</summary>
    public const string NotApproved = "not_approved";

    /// <summary>DLV-066: the task branch moved after the review; the task goes back to IN_REVIEW.</summary>
    public const string ReviewedShaMismatch = "reviewed_sha_mismatch";

    /// <summary>The task worktree has uncommitted changes (DLV-025); nothing changed.</summary>
    public const string FinalizeDirty = "finalize_dirty";

    public const string BranchMissing = "branch_missing";

    /// <summary>DLV-082: the integration branch does not exist; fail closed.</summary>
    public const string BaseMissing = "base_missing";

    public const string Cancelled = "integration_cancelled";

    public const string InvalidRequest = "invalid_request";

    /// <summary>The scratch worktree id derived for the base proof is a task id of this spec.</summary>
    public const string ScratchIdTaken = "scratch_id_taken";

    /// <summary>The scratch worktree did not check out the candidate (a stale branch survived); retried by the next call.</summary>
    public const string ScratchMismatch = "scratch_mismatch";

    /// <summary>Q15/DLV-065: the proof failed on the candidate; the candidate is discarded and the task BLOCKED (Quality).</summary>
    public const string BaseTestsFailed = "base_tests_failed";

    /// <summary>DLV-065: the proof could not run on the candidate (refused, missing program, runner error); BLOCKED (Environmental).</summary>
    public const string BaseTestsNotRun = "base_tests_not_run";

    /// <summary>The scratch worktree of a base run could not be removed (a warning; the orphan sweep retries).</summary>
    public const string ScratchCleanupFailed = "scratch_cleanup_failed";
}
