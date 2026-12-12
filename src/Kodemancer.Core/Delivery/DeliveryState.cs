using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>Task states (BLUEPRINT §4); <c>DONE</c> is only ever confirmed from Git (DLV-001).</summary>
public enum DeliveryTaskStatus
{
    Todo,
    InProgress,
    InReview,
    ChangesRequested,
    Approved,
    Integrating,
    Done,
    Blocked,
    NeedsYou,
}

/// <summary>
/// M3-03: what a task is doing now, persisted with the status so a reopened app draws the board without live events. Display
/// only: the runner dispatches on the status, never on the phase. Kept through NEEDS_YOU and BLOCKED (the card keeps its
/// column), null before the first attempt and once DONE.
/// </summary>
public enum TaskPhase
{
    Executing,
    Proving,
    Reviewing,
    Integrating,
}

/// <summary>Who acts on a block (DLV-009).</summary>
public enum BlockClass
{
    Quality,
    Environmental,
    Budget,
}

public enum FindingSeverity
{
    High,
    Medium,
    Low,
}

public enum FindingStatus
{
    Open,
    Resolved,

    /// <summary>Recorded but never blocking (DLV-053, out of the diff); kept so its id is never reused (DLV-054).</summary>
    Observation,
}

/// <summary>Why a task waits for the human without counting an attempt (BLUEPRINT §4.1).</summary>
public enum NeedsYouKind
{
    HostSetup,
    NeedsScope,
    Question,
    PendingApproval,
    ExternalEdit,

    /// <summary>
    /// Supervised's wait before integration. M3-37: no longer raised (Supervised left v1); kept so states written before still
    /// load, and a run accepts such a task as Guided would have (it was tested and approved).
    /// </summary>
    Acceptance,

    /// <summary>The task or spec budget cap is reached (BLUEPRINT §4.1).</summary>
    Budget,

    /// <summary>
    /// The reviewer says the work removes or weakens existing tests or checks (BLUEPRINT §4.1). M3-36: no longer raised (such work
    /// is always rejected and redone); kept so states written before still load, and a run redoes such a task.
    /// </summary>
    WeakenedChecks,
}

/// <summary>Spec-level orchestrator state, <c>.kodemancer/state/&lt;spec&gt;.json</c>. Agents never write it (RPL-017).</summary>
public sealed record SpecState
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public required string SpecId { get; init; }

    public required SpecStatus Status { get; init; }

    public SpecApproval? Approval { get; init; }

    /// <summary>
    /// M3-22k: the SHA-256 of each skill's approved bytes (the spec's copy, DLV-005), by name; a session with a skill that no
    /// longer matches, or is not listed, waits for approval like an edited task file. Null for a spec approved before M3-22k
    /// (its spec-local skills keep working unchecked, as builder skills).
    /// </summary>
    public IReadOnlyDictionary<string, string>? SkillHashes { get; init; }

    /// <summary>M2-29: set by the first <c>deliver</c>; until then an approved spec is queued, not active (<see cref="Runner.ProjectGate"/>).</summary>
    public bool Delivering { get; init; }

    public IReadOnlyList<TaskState> Tasks { get; init; } = [];

    /// <summary>M2-18 final verification (DLV-095, RPL-045); null until it first runs.</summary>
    public FinalVerificationState? Final { get; init; }

    /// <summary>M2-19: the user's branch (short name) and its SHA when the plan was approved; null when HEAD was detached.</summary>
    public string? BaseBranch { get; init; }

    public string? BaseSha { get; init; }

    /// <summary>M2-19: the hand-off to <see cref="BaseBranch"/> at COMPLETED, saved so it runs once.</summary>
    public HandoffState? Handoff { get; init; }

    /// <summary>
    /// M3-24 (7): set when an Autonomous run ended with the feature waiting for the human; the feature then no longer holds
    /// the project's slot (<see cref="Runner.ProjectGate.HoldsSlot"/>), so the queue goes on. Cleared when a run of it starts.
    /// </summary>
    public FeaturePark? Parked { get; init; }

    /// <summary>
    /// M3-33: the fixes the person planned and approved for this feature after its final check held it, oldest first. Durable:
    /// once a planned fix exists, a final check that fails again holds the feature (no automatic fix task is proposed again),
    /// and a feature with a planned fix is never handed off without a passing final check (<see cref="Runner.HeldHandoff"/>).
    /// </summary>
    public IReadOnlyList<FixRound> Fixes { get; init; } = [];

    /// <summary>
    /// M3-39: the person and the AI changed the same file: the question, its answer and how far applying it got; null when never
    /// asked. Its backups are listed apart (<see cref="FileBackups"/>), so a state rebuilt from Git keeps them.
    /// </summary>
    public Runner.SameFileState? SameFile { get; init; }
}

/// <summary>
/// M3-33: one approved fix of a held feature: its number (1, 2...), the fix's title, the task ids it added to the feature (task
/// files like the plan's, committed on the feature's branch) and who approved it when.
/// </summary>
public sealed record FixRound(int Round, string Title, IReadOnlyList<string> TaskIds, DateTimeOffset ApprovedAt, string ApprovedBy);

public enum FinalVerificationStatus
{
    /// <summary>Failed once; the final-fix task waits for the human's confirmation.</summary>
    FixProposed,

    /// <summary>The human confirmed the fix task; the next run delivers it, then verifies once more.</summary>
    FixConfirmed,

    Passed,

    /// <summary>Failed after the fix task (or the human declined it): the spec completes with the failure reported.</summary>
    Failed,

    /// <summary>The verification could not run; completion went ahead with a notice (DLV-095).</summary>
    Unavailable,

    /// <summary>
    /// M3-33: the person approved a planned fix for the held feature (<see cref="SpecState.Fixes"/>); the next run builds its
    /// tasks, then the final check runs again on every goal. Never handed off as it is.
    /// </summary>
    FixPlanned,
}

/// <param name="Unmet">The unmet global criteria (or the failed proof), as text.</param>
/// <param name="Pending">Criteria the evidence check left unverified (DLV-055): not met, not blocking.</param>
public sealed record FinalVerificationState(FinalVerificationStatus Status, string Detail, IReadOnlyList<string> Unmet, IReadOnlyList<string> Pending,
    DateTimeOffset At)
{
    public FinalFixTask? Fix { get; init; }

    /// <summary>M2-26: who confirmed the fix task; null while proposed, declined or never proposed.</summary>
    public FinalFixConfirmedBy? ConfirmedBy { get; init; }

    /// <summary>M2-30: the mode that confirmed the fix itself (Guided or Autonomous); null unless <see cref="ConfirmedBy"/> is <c>Mode</c>.</summary>
    public AutonomyMode? ConfirmedMode { get; init; }

    /// <summary>
    /// M3-13: every proof command as the verification ran it on the integration tip (the last run of each entry, so a flaky
    /// pass shows its rerun), redacted (DLV-048). Empty when the verification could not run, and in files written before M3-13.
    /// </summary>
    public IReadOnlyList<ProofRun> Proofs { get; init; } = [];

    /// <summary>M3-13: each global criterion as the reviewer judged it, with its evidence or reason; empty before M3-13 or when no review ran.</summary>
    public IReadOnlyList<FinalCriterion> Criteria { get; init; } = [];

    /// <summary>M3-22h: when the check that gave this verdict started (the Board's "Took 3:41"); null in files written before M3-22h.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>
    /// M3-22i: the planner's "How to try it" as the check confirmed it on the finished work (steps it could not find dropped or
    /// replaced, redacted), so the report draws the same on every reopen; null when the plan had none, nothing was left, the
    /// proofs did not pass, or the file was written before M3-22i.
    /// </summary>
    public TryIt.TryItPlan? TryIt { get; init; }
}

/// <summary>M3-13: how the final verification judged one global criterion (DLV-055: unverified is not met, not blocking).</summary>
public enum FinalCriterionStatus
{
    Met,
    NotMet,
    Unverified,
}

/// <summary>M3-13: one global criterion as judged: its reference (<c>G1</c>), its text, the verdict and the reviewer's evidence or reason (redacted).</summary>
public sealed record FinalCriterion(string Ref, string Text, FinalCriterionStatus Status, string? Evidence);

/// <summary>M2-26 (O5 b): the human (<c>confirm_final_fix</c>) or the mode, which confirms the fix itself (M2-26; M3-37 removed Supervised, which left it to the human).</summary>
public enum FinalFixConfirmedBy
{
    Human,
    Mode,
}

/// <summary>The single <c>final_fix</c> task (DLV-095): next id, union of scopes and proofs, the unmet criteria as acceptance criteria.</summary>
public sealed record FinalFixTask(string Id, TaskTier Tier, IReadOnlyList<string> DependsOn, IReadOnlyList<string> Scope, IReadOnlyList<string> Proof,
    IReadOnlyList<string> Criteria)
{
    public const string Kind = "final_fix";

    public TaskDocument ToDocument() => new(Id, "Final fix (" + Kind + ")", DependsOn, Scope, Tier, [], Proof, [],
        "Make the spec's unmet global criteria hold on the integrated work; the final verification found them unmet (DLV-095).", Criteria, []);

    /// <summary>Stands in for the file hash the human approves (DLV-005): the task exists only in the state.</summary>
    public string Hash() => AtomicFile.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(this, DeliveryJson.Options));
}

/// <summary>Plan approval: who and when, and the SHA-256 of <c>spec.md</c> as approved.</summary>
public sealed record SpecApproval(DateTimeOffset ApprovedAt, string ApprovedBy, string SpecHash);

/// <summary>Execution state of one task (RPL-017: owned by the orchestrator, never by the task file).</summary>
public sealed record TaskState
{
    public required string TaskId { get; init; }

    public DeliveryTaskStatus Status { get; init; } = DeliveryTaskStatus.Todo;

    /// <summary>M3-03: null in files written before it, which still load.</summary>
    public TaskPhase? Phase { get; init; }

    /// <summary>Rejections counted so far (DLV-070); <see cref="AttemptLog"/> has the tier of each attempt.</summary>
    public int Attempts { get; init; }

    public IReadOnlyList<AttemptRecord> AttemptLog { get; init; } = [];

    public string? TestedSha { get; init; }

    public string? ReviewedSha { get; init; }

    public IReadOnlyList<string> RejectedShas { get; init; } = [];

    public IReadOnlyList<Finding> Findings { get; init; } = [];

    public BlockInfo? Block { get; init; }

    public IReadOnlyList<NeedsYouRecord> NeedsYou { get; init; } = [];

    /// <summary>SHA-256 of the task file bytes at approval; a different hash later is an external edit (DLV-005).</summary>
    public string? ApprovalHash { get; init; }

    // M2-11 runner fields (additive, optional: files written before them still load).

    /// <summary>The integration tip the task branch was created from (M2-07: the executor's diff base).</summary>
    public string? BaseSha { get; init; }

    /// <summary>Proof runs in the current attempt (DLV-033); reset when a rejection starts a new attempt.</summary>
    public int TestCycles { get; init; }

    /// <summary>The last failed proof run's signature (DLV-034/035) and redacted output tail (for the next brief).</summary>
    public FailureSignature? LastFailure { get; init; }

    public string? LastFailureTail { get; init; }

    /// <summary>DLV-037: the attempt's single flaky rerun is spent.</summary>
    public bool RerunUsed { get; init; }

    /// <summary>RPL-022: the summary of an interrupted session, for the next brief; and how many in a row.</summary>
    public string? Progress { get; init; }

    public int Interruptions { get; init; }

    /// <summary>Reviews that ended without a usable verdict in this attempt (not attempts, DLV-070).</summary>
    public int ReviewRetries { get; init; }

    /// <summary>Finding ids the executor has contested (RPL-020 b: once per finding).</summary>
    public IReadOnlyList<string> Contested { get; init; } = [];

    /// <summary>The executor's last submitted result (claims for the reviewer and the receipt).</summary>
    public ExecutorResult? LastResult { get; init; }

    public string? ReviewerModel { get; init; }

    /// <summary>The lowest tier for the next attempts, set by the human's "retry one tier up" (Q12).</summary>
    public TaskTier? TierFloor { get; init; }

    /// <summary>The human's note for the next executor brief (Q12 "retry with a note").</summary>
    public string? Note { get; init; }

    /// <summary>Where a NEEDS_YOU task resumes once the human answers.</summary>
    public DeliveryTaskStatus? ResumeStatus { get; init; }

    /// <summary>The reviewed SHA the human accepted (an acceptance wait written before M3-37); kept so the review says who added it.</summary>
    public string? AcceptedSha { get; init; }

    /// <summary>Decision Log M1 Q2: the host setup a waiting task asked for; <c>setup-done</c> runs its verify command.</summary>
    public HostSetupRequest? HostSetup { get; init; }

    /// <summary>M3-24: what Autonomous mode decided alone for this task, in order (the receipt's "decided alone" and the card's chip).</summary>
    public IReadOnlyList<AloneDecision> DecidedAlone { get; init; } = [];

    /// <summary>M3-24 (3): the planner's one rewrite of the stuck task; the next attempts use it in place of the file's text.</summary>
    public TaskRewrite? Rewrite { get; init; }

    /// <summary>
    /// M3-36: the stuck task's one automatic retry was tried (saved before anything was spent on it); the person's own answer
    /// clears it. False in files written before it.
    /// </summary>
    public bool AutoRetried { get; init; }

    /// <summary>
    /// M3-34: the exact paths the person allowed for this task beyond its scope ("Allow these files"), each answer with its time.
    /// Written in the same save as the answer; kept through retries and reworks; empty in files written before it.
    /// </summary>
    public IReadOnlyList<ScopeGrant> ScopeGrants { get; init; } = [];

    /// <summary>
    /// M3-22a: the last run of the project's setup commands in this task's workspace (facts for the brief, the block and the
    /// rewrite). Null before any run and in files written before it.
    /// </summary>
    public Setup.SetupResult? LastSetup { get; init; }
}

public sealed record AttemptRecord(int Number, TaskTier Tier, string? Model, DateTimeOffset StartedAt)
{
    /// <summary>M3-22d: the reasoning effort the tier was bound with; null when none was set or in files written before it.</summary>
    public Models.Effort? Effort { get; init; }

    /// <summary>M3-22d: the catalog's display name of <see cref="Model"/> at the attempt's start; null when unknown (the id is shown).</summary>
    public string? ModelName { get; init; }
}

/// <summary>A reviewer finding kept by id across rounds.</summary>
public sealed record Finding(
    string Id,
    FindingSeverity Severity,
    string Location,
    string Description,
    string Expected,
    string Recommendation,
    FindingStatus Status);

/// <summary>A block: stable machine code (DLV-008), exactly one class (DLV-009) and human detail.</summary>
public sealed record BlockInfo(string Code, BlockClass Class, string Detail)
{
    /// <summary>Q12: 1-4 options generated by code from the facts; <c>unblock</c> applies one by id.</summary>
    public IReadOnlyList<UnblockOption> Options { get; init; } = [];

    /// <summary>Value equality, the option list compared item by item (a loaded list is another instance).</summary>
    public bool Equals(BlockInfo? other) =>
        other is not null && Code == other.Code && Class == other.Class && Detail == other.Detail && Options.SequenceEqual(other.Options);

    public override int GetHashCode() => HashCode.Combine(Code, Class, Detail);
}

public sealed record NeedsYouRecord(NeedsYouKind Kind, string Detail, DateTimeOffset At);
