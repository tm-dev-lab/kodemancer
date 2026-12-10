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
public sealed record BlockInfo(string Code, BlockClass Class, string Detail);

public sealed record NeedsYouRecord(NeedsYouKind Kind, string Detail, DateTimeOffset At);
