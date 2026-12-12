using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

public enum ReviewVerdict
{
    Approved,
    ChangesRequested,
}

/// <summary>An acceptance criterion of the task and whether the reviewer found it met, with the cited evidence.</summary>
public sealed record CriterionCoverage(int Number, string Text, bool Met, string? Evidence);

/// <summary>One proof command as run by the app: exit code (null when it never exited), timeout, duration and output tail.</summary>
public sealed record ProofRun(string Command, int? ExitCode, bool TimedOut, long DurationMs, string OutputTail);

public sealed record ReviewRecord(string ReviewerModel, ReviewVerdict Verdict, string ReviewedSha);

public sealed record ResolvedFinding(string Id, FindingSeverity Severity);

/// <summary>Tokens and cost of the task for one model tier.</summary>
public sealed record TierSpend(string Tier, long InputTokens, long OutputTokens, decimal Usd);

/// <summary>
/// Per-task receipt (BLUEPRINT §6 plus the cheap DLV-090 facts). The test command is the task's proof list (principle 9). The
/// integration commit SHA is not a field: the receipt is committed inside that commit, so the SHA comes from Git.
/// </summary>
public sealed record Receipt
{
    public required string SpecId { get; init; }

    public required string TaskId { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<CriterionCoverage> Criteria { get; init; }

    public required IReadOnlyList<string> Proof { get; init; }

    public required IReadOnlyList<ProofRun> ProofRuns { get; init; }

    public required string TestedSha { get; init; }

    /// <summary>DLV-090: true when integration reused the tested evidence (same tree, DLV-062) instead of rerunning the proof.</summary>
    public required bool EvidenceReusedAtIntegration { get; init; }

    /// <summary>DLV-090: every attempt with its tier and model.</summary>
    public IReadOnlyList<AttemptRecord> Attempts { get; init; } = [];

    public required ReviewRecord Review { get; init; }

    public IReadOnlyList<ResolvedFinding> FindingsResolved { get; init; } = [];

    public IReadOnlyList<TierSpend> Spend { get; init; } = [];

    public IReadOnlyList<string> Pending { get; init; } = [];

    /// <summary>
    /// M3-27: where the prices of the task's models came from (catalog source and date), or that no price was found
    /// (<see cref="PriceRecord.Priced"/> false: that model's spend counts as $0). Empty in receipts made before M3-27.
    /// </summary>
    public IReadOnlyList<PriceRecord> Prices { get; init; } = [];

    /// <summary>M2-26: for the <c>final_fix</c> task only, who confirmed it (the human or the run's mode, Guided or Autonomous).</summary>
    public FinalFixConfirmedBy? ConfirmedBy { get; init; }

    /// <summary>M3-24: every decision Autonomous mode took alone for this task (kind, reason, time, details; redacted).</summary>
    public IReadOnlyList<AloneDecision> DecidedAlone { get; init; } = [];

    /// <summary>
    /// M3-22d: the last run of the project's setup in this task's workspace (redacted), so the receipt keeps it beside what was
    /// decided alone (the Board's "Decided alone" says each one is in the receipt); null when none ran and in older receipts.
    /// </summary>
    public Setup.SetupResult? Setup { get; init; }

    /// <summary>M3-34: the exact paths outside the scope that the person allowed for this task; empty in receipts made before it.</summary>
    public IReadOnlyList<string> AllowedByPerson { get; init; } = [];

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public byte[] ToJson() => DeliveryJson.Serialize(this);

    public static Result<Receipt, DeliveryError> FromJson(ReadOnlySpan<byte> json) => DeliveryJson.Deserialize<Receipt>(json);
}
