using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;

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
    Acceptance,

    /// <summary>The task or spec budget cap is reached (BLUEPRINT §4.1).</summary>
    Budget,

    /// <summary>The reviewer says the work removes or weakens existing tests or checks (BLUEPRINT §4.1).</summary>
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

    public IReadOnlyList<TaskState> Tasks { get; init; } = [];
}

/// <summary>Plan approval: who and when, and the SHA-256 of <c>spec.md</c> as approved.</summary>
public sealed record SpecApproval(DateTimeOffset ApprovedAt, string ApprovedBy, string SpecHash);

/// <summary>Execution state of one task (RPL-017: owned by the orchestrator, never by the task file).</summary>
public sealed record TaskState
{
    public required string TaskId { get; init; }

    public DeliveryTaskStatus Status { get; init; } = DeliveryTaskStatus.Todo;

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

    /// <summary>The reviewed SHA the human accepted (Supervised, weakened checks); integration does not wait twice for it.</summary>
    public string? AcceptedSha { get; init; }
}

public sealed record AttemptRecord(int Number, TaskTier Tier, string? Model, DateTimeOffset StartedAt);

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
